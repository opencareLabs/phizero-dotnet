using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization;

namespace PHIZero;

/// <summary>How one hop is locked. Same fields as the Python HopLock.</summary>
public sealed record HopLock(
    [property: JsonPropertyName("engine")] string Engine,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("endpoint")] string Endpoint,
    [property: JsonPropertyName("lock")] string Lock,
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("problem")] string? Problem = null);

/// <summary>
/// Data in transit: every hop must be locked. http://, ws://, plain RTP/SIP and plain gRPC are
/// refused. https, wss, grpcs, sips and srtp pass when TLS is at least the policy minimum (1.2+).
/// srtp:// marks a media hop as SRTP (encrypted RTP); rtp:// fails. With probe, PHIZero opens a
/// real TLS handshake (with the client certificate when mtls is set) and reports the version.
/// </summary>
public static class Transit
{
    static readonly Dictionary<string, int?> Locked = new()
        { ["https"] = 443, ["wss"] = 443, ["grpcs"] = 443, ["sips"] = 5061, ["srtp"] = null, ["tls"] = 443 };
    static readonly HashSet<string> Plain = ["http", "ws", "rtp", "sip", "grpc", "tcp", "udp", "ftp"];

    public static HopLock CheckEngine(Engine e, TransitSettings transit, bool probe = false, int timeoutMs = 5000)
    {
        var ep = e.Endpoint.Trim();
        if (ep is "inproc" or "local") return new(e.Name, e.Kind, ep, "in-process", true);
        if (!Uri.TryCreate(ep, UriKind.Absolute, out var u)) return new(e.Name, e.Kind, ep, "NONE", false, "unknown scheme ''");
        var scheme = u.Scheme.ToLowerInvariant();
        if (scheme == "unix") return new(e.Name, e.Kind, ep, "local socket", true);
        if (Plain.Contains(scheme)) return new(e.Name, e.Kind, ep, "NONE", false, $"{scheme}:// sends data in plain text; use the TLS form");
        if (!Locked.ContainsKey(scheme)) return new(e.Name, e.Kind, ep, "NONE", false, $"unknown scheme '{scheme}'");
        if (transit.RequireMtls && e.Mtls is null)
            return new(e.Name, e.Kind, ep, "TLS (config)", false, "policy requires mTLS but no client cert is set");
        var tag = e.Mtls is not null ? "mTLS" : "TLS";
        if (scheme == "srtp") return new(e.Name, e.Kind, ep, $"SRTP (config, min {transit.MinTls})", true);
        if (!probe) return new(e.Name, e.Kind, ep, $"{tag} (config, min {transit.MinTls})", true);
        try
        {
            var v = ProbeTls(u.Host, u.IsDefaultPort || u.Port < 0 ? Locked[scheme]!.Value : u.Port, transit.MinTls, e.CaFile, e.Mtls, timeoutMs);
            return new(e.Name, e.Kind, ep, $"{tag} {v}", true);
        }
        catch (Exception ex)
        {
            var msg = ex.Message.Length > 120 ? ex.Message[..120] : ex.Message;
            return new(e.Name, e.Kind, ep, "NONE", false, $"TLS probe failed: {ex.GetType().Name}: {msg}");
        }
    }

    /// <summary>Handshake once; return the negotiated version ("TLSv1.3"). Throws if below min_tls or the cert is bad.</summary>
    public static string ProbeTls(string host, int port, string minTls, string? caFile = null, MtlsSettings? mtls = null, int timeoutMs = 5000)
    {
        var protocols = minTls == "1.3" ? SslProtocols.Tls13 : SslProtocols.Tls12 | SslProtocols.Tls13;
        using var tcp = new TcpClient();
        if (!tcp.ConnectAsync(host, port).Wait(timeoutMs)) throw new TimeoutException($"connect to {host}:{port} timed out");
        X509Certificate2? ca = caFile is null ? null : X509CertificateLoader.LoadCertificateFromFile(caFile);
        using var ssl = new SslStream(tcp.GetStream(), false, (_, cert, chain, errors) =>
        {
            if (errors == SslPolicyErrors.None) return true;
            if (ca is null || cert is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0) return false;
            using var ch = new X509Chain();
            ch.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            ch.ChainPolicy.CustomTrustStore.Add(ca);
            ch.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return ch.Build(X509CertificateLoader.LoadCertificate(cert.GetRawCertData()));
        });
        var opts = new SslClientAuthenticationOptions { TargetHost = host, EnabledSslProtocols = protocols };
        if (mtls is not null)
            opts.ClientCertificates = [X509Certificate2.CreateFromPemFile(mtls.Cert, mtls.Key)];
        ssl.AuthenticateAsClientAsync(opts).Wait(timeoutMs);
        if (!ssl.IsAuthenticated) throw new AuthenticationException("TLS handshake did not finish");
        return ssl.SslProtocol switch
        {
            SslProtocols.Tls13 => "TLSv1.3",
            SslProtocols.Tls12 => "TLSv1.2",
            var p => throw new AuthenticationException($"negotiated {p}, below the policy minimum"),
        };
    }

    public static List<HopLock> CheckAll(IEnumerable<Engine> engines, TransitSettings transit, bool probe = false) =>
        engines.Select(e => CheckEngine(e, transit, probe)).ToList();
}
