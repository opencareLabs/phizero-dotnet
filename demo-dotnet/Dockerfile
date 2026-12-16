# PHIZero .NET demo agent image. Built from the linux-x64 publish output (run.ps1 publishes it).
# The network is used only to pull the base image; models are mounted read-only at run time and
# the container runs on a Docker --internal network.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 VG_SUBNET=172.31.0.0/24 VG_INTERNAL_NAMES=agent,llm,cloudtts,localtts
WORKDIR /app
# Whisper.net's CPU build needs OpenMP; its libraries look each other up by soname (*.so.0),
# which a NuGet package cannot carry as symlinks.
RUN apt-get update && apt-get install -y --no-install-recommends libgomp1 && rm -rf /var/lib/apt/lists/*
COPY demo-dotnet/build/agent/ /app/
RUN cd /app/runtimes/linux-x64 && for f in *.so; do ln -sf "$f" "$f.0"; done && rm -rf /app/runtimes/linux-arm /app/runtimes/linux-arm64
COPY demo-dotnet/build/cli/ /cli/
COPY demo-dotnet/policy.yaml /app/policy.yaml
COPY demo-dotnet/system-prompt.txt /app/system-prompt.txt
ENV LD_LIBRARY_PATH=/app/runtimes/linux-x64
ENTRYPOINT ["dotnet", "/app/PHIZero.DemoAgent.dll"]
