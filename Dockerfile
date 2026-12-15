# syntax=docker/dockerfile:1

# Cross-compilation image for BetterRadio: builds the Windows x64 Rust core
# (cargo-xwin + MSVC target) and the .NET Framework 3.5 C# mod with .NET SDK
# MSBuild + PowerShell 7. Rust dependencies and the Windows SDK/CRT are
# pre-warmed in the image, so repeated builds only recompile changed crates.

FROM mcr.microsoft.com/dotnet/sdk:8.0-bookworm-slim

ENV DEBIAN_FRONTEND=noninteractive \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    CARGO_HOME=/opt/cargo \
    RUSTUP_HOME=/opt/rustup \
    CARGO_TARGET_DIR=/opt/cargo-target \
    XWIN_CACHE_DIR=/opt/xwin-cache \
    PATH="/opt/cargo/bin:/opt/microsoft/powershell/7:${PATH}"

RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        build-essential \
        ca-certificates \
        clang \
        curl \
        git \
        libssl-dev \
        lld \
        llvm \
        pkg-config \
        unzip \
        xz-utils \
    && rm -rf /var/lib/apt/lists/*

# Rust toolchain with the Windows MSVC target and cargo-xwin.
RUN curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs \
        | sh -s -- -y --profile minimal --default-toolchain stable \
    && cargo install --locked cargo-xwin \
    && rustup target add x86_64-pc-windows-msvc

# PowerShell 7 is used by src/Tools/pack_core.ps1. Expose it as `powershell`
# because the legacy csproj invokes that command name.
ARG PWSH_VERSION=7.4.6
RUN curl -fsSL -o /tmp/pwsh.tar.gz \
        "https://github.com/PowerShell/PowerShell/releases/download/v${PWSH_VERSION}/powershell-${PWSH_VERSION}-linux-x64.tar.gz" \
    && mkdir -p /opt/microsoft/powershell/7 \
    && tar -zxf /tmp/pwsh.tar.gz -C /opt/microsoft/powershell/7 \
    && chmod +x /opt/microsoft/powershell/7/pwsh \
    && ln -sf /opt/microsoft/powershell/7/pwsh /usr/local/bin/pwsh \
    && ln -sf /opt/microsoft/powershell/7/pwsh /usr/local/bin/powershell \
    && rm /tmp/pwsh.tar.gz

# Pre-warm the NuGet cache (.NET 3.5 reference assemblies) used by the C# build.
# Copy only the restore inputs so changing stub source files does not invalidate
# the image and force a full toolchain rebuild.
COPY tests/ReferenceStubs/Directory.Build.props /opt/warm/tests/ReferenceStubs/
COPY tests/ReferenceStubs/UnityEngine/UnityEngine.csproj /opt/warm/tests/ReferenceStubs/UnityEngine/
RUN dotnet restore /opt/warm/tests/ReferenceStubs/UnityEngine/UnityEngine.csproj --nologo

# Pre-build all Rust dependencies for x86_64-pc-windows-msvc so they live in
# the image's target cache. Only the radio_core crate itself is rebuilt later.
COPY native/Cargo.toml native/Cargo.lock /opt/warm/native/
RUN mkdir -p /opt/warm/native/src \
    && : > /opt/warm/native/src/lib.rs \
    && cd /opt/warm/native \
    && cargo xwin build --release --target x86_64-pc-windows-msvc --lib --locked \
    && rm -rf /opt/warm

# Game managed assemblies needed by the C# compiler. The CI image workflow
# downloads them from the private game-refs repository into ./game-refs before
# running `docker build`; local builds do the same with docker/build.ps1.
COPY game-refs/UnityEngine.dll game-refs/MSCLoader.dll game-refs/PlayMaker.dll /opt/game-refs/

# Keep the pre-warmed NuGet cache path stable even when a CI job container
# overrides HOME (GitHub Actions sets HOME=/github/home).
ENV NUGET_PACKAGES=/root/.nuget/packages

COPY docker/build.sh /usr/local/bin/build-betterradio
RUN chmod +x /usr/local/bin/build-betterradio

WORKDIR /work
ENTRYPOINT ["/usr/local/bin/build-betterradio"]
