FROM mcr.microsoft.com/dotnet/sdk:10.0
RUN apt-get update -qq && apt-get install -y -qq openjdk-17-jdk-headless >/dev/null && rm -rf /var/lib/apt/lists/*
RUN dotnet workload install maui-android --skip-manifest-update
ENV JAVA_HOME=/usr/lib/jvm/java-17-openjdk-amd64 DOTNET_CLI_TELEMETRY_OPTOUT=1
