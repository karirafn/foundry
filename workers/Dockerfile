ARG BASE_IMAGE=foundry-claude-base:local
FROM ${BASE_IMAGE}
LABEL dev.foundry.image=worker

# Every toolchain is installed unconditionally (ADR 0109); /opt/foundry/toolchain.sh reports what
# the image has.

# .NET SDKs — every channel Microsoft's release index lists as active or maintenance, selected by
# install-dotnet-sdks.sh (ADR 0109); no SDK version is named here. The index is ADDed rather than
# fetched inside the RUN because Docker re-fetches an ADD URL on every build and invalidates the cache
# only when its content changes, so the SDK layer rebuilds exactly when a release changes the index.
# Packages come from Microsoft's apt feed, verified against its GPG signing key.
# csharp-ls (the C# language server registered by the baked csharp-lsp plugin) is pinned in
# .config/dotnet-tools.json, the single source of its version, which Dependabot tracks. The Aspire CLI
# (aspire.cli in the same manifest) is installed the same way, from nuget.org with no repository
# nuget.config in scope, so it needs no feed credentials. Its package ships a native binary with mode
# 744, which root owns here, so it is opened to node explicitly.
COPY .config/dotnet-tools.json /tmp/dotnet-tools.json
COPY install-dotnet-sdks.sh /tmp/install-dotnet-sdks.sh
ADD https://builds.dotnet.microsoft.com/dotnet/release-metadata/releases-index.json /tmp/releases-index.json
RUN apt-get update && \
    apt-get install -y --no-install-recommends curl gnupg && \
    curl -fsSL https://packages.microsoft.com/keys/microsoft.asc \
        | gpg --dearmor -o /usr/share/keyrings/microsoft-archive-keyring.gpg && \
    echo "deb [arch=amd64 signed-by=/usr/share/keyrings/microsoft-archive-keyring.gpg] https://packages.microsoft.com/repos/microsoft-debian-bookworm-prod bookworm main" \
        > /etc/apt/sources.list.d/microsoft.list && \
    apt-get update && \
    bash /tmp/install-dotnet-sdks.sh /tmp/releases-index.json && \
    dotnet tool install --tool-path /usr/local/bin dotnet-ef && \
    csharp_ls_version=$(jq -er '.tools["csharp-ls"].version' /tmp/dotnet-tools.json) && \
    dotnet tool install --tool-path /usr/local/bin csharp-ls --version "$csharp_ls_version" && \
    aspire_version=$(jq -er '.tools["aspire.cli"].version' /tmp/dotnet-tools.json) && \
    dotnet tool install --tool-path /usr/local/bin Aspire.Cli --version "$aspire_version" && \
    chmod a+rx "$(readlink -f /usr/local/bin/aspire)" && \
    rm -rf /var/lib/apt/lists/* && \
    rm -f /tmp/dotnet-tools.json /tmp/install-dotnet-sdks.sh /tmp/releases-index.json

# Claude Code plugin registering csharp-ls as the C# LSP server. The entrypoint loads it when
# csharp-ls is on PATH.
COPY claude-plugins/csharp-lsp /opt/claude-plugins/csharp-lsp

# Worker roles (ADR 0095): each role's Claude Code plugin and prompts, plus the shared plugin loaded
# for every role. The entrypoint loads the run's role and shared with --plugin-dir. Read-only to
# node so a run cannot rewrite the instructions it or a later run is given.
COPY roles /opt/foundry/roles
RUN chmod -R a-w,a+rX /opt/foundry/roles

# Language guidance (ADR 0135): each language's Language Rules, read by the shared plugin's loader hook, and its
# Claude Code plugin of Language Skills, which the entrypoint loads when the repository holds that language's project
# files. Read-only to node, like the roles.
COPY languages /opt/foundry/languages
RUN chmod -R a-w,a+rX /opt/foundry/languages

# Toolchain report (ADR 0109): Foundry runs it as the entrypoint of a probe container against each new
# image and gates toolchain-dependent prompt sections on what it prints. Read-only to node, like the
# roles, so a run cannot change what a later probe reports.
COPY toolchain.sh /opt/foundry/toolchain.sh
RUN chmod 555 /opt/foundry/toolchain.sh

# Package-source helpers, sourced by both the entrypoint and the dependency scan so the two restore
# through the same Package Source Proxy path (ADR 0112). The scan is the command of a token-free
# container Foundry runs against a reviewed change. Read-only to node, like the toolchain report,
# so a run cannot change what a later container sources or runs.
COPY package-sources.sh /opt/foundry/package-sources.sh
RUN chmod 444 /opt/foundry/package-sources.sh
COPY scan/scan.sh /opt/foundry/scan.sh
RUN chmod 555 /opt/foundry/scan.sh
# The Checks Run wrapper (ADR 0146): the command of a credential-free container that runs a repository's
# .foundry/checks.sh. Read-only to node, like the scan.
COPY checks/checks.sh /opt/foundry/checks.sh
RUN chmod 555 /opt/foundry/checks.sh

# Angular CLI
RUN npm install -g @angular/cli@21

# Ruby, for repositories' own CI scripts.
RUN apt-get update && \
    apt-get install -y --no-install-recommends ruby && \
    rm -rf /var/lib/apt/lists/*

# Chromium and fonts. Screenshots a run takes must look like the app a user sees, so the browser must
# ship full ICU locale data and Roboto must be the sans-serif default:
#  - Neither Debian's chromium nor Playwright's build carries is-IS data (its icudtl.dat is trimmed), so
#    Intl silently formats English ("1,234,567.5" where Icelandic is "1.234.567,5"). Playwright's build has its
#    icudtl.dat replaced with the full icu4c data of the same major version; a different major makes Chromium
#    refuse to start, which check-chromium.sh below reports.
#  - The only sans-serif otherwise is DejaVu Sans, about 13% wider than Roboto, so layouts measure wider than
#    in production. fonts-roboto alone does not change what system-ui resolves to, hence the fontconfig alias.
# The shared libraries are Playwright's debian12-x64 chromium dependency list (playwright-core nativeDeps); its
# font packages are left out so Roboto and DejaVu stay the only sans-serif candidates.
# CHROME_BIN points Angular test runners and Playwright at the browser. check-chromium.sh fails the build
# when the locale data or the Roboto default regresses.
ARG ICU_VERSION=78.1
ARG ICU_DATA_SHA256=0f7b03e88759b04b0d8e3b27efa5ccd6d01d2f7a03348e0de9317004ac167f51
ENV PLAYWRIGHT_BROWSERS_PATH=/opt/playwright-browsers
RUN apt-get update && \
    apt-get install -y --no-install-recommends \
        fontconfig \
        fonts-roboto \
        unzip \
        libasound2 \
        libatk-bridge2.0-0 \
        libatk1.0-0 \
        libatspi2.0-0 \
        libcairo2 \
        libcups2 \
        libdbus-1-3 \
        libdrm2 \
        libgbm1 \
        libglib2.0-0 \
        libnspr4 \
        libnss3 \
        libpango-1.0-0 \
        libx11-6 \
        libxcb1 \
        libxcomposite1 \
        libxdamage1 \
        libxext6 \
        libxfixes3 \
        libxkbcommon0 \
        libxrandr2 && \
    rm -rf /var/lib/apt/lists/* && \
    node /opt/claude-code/node_modules/playwright-core/cli.js install chromium --no-shell && \
    chrome_dir="$(dirname "$(find "$PLAYWRIGHT_BROWSERS_PATH" -type f -name chrome -path '*/chrome-linux*/chrome' | head -n1)")" && \
    test -f "$chrome_dir/icudtl.dat" && \
    curl -fsSL "https://github.com/unicode-org/icu/releases/download/release-${ICU_VERSION}/icu4c-${ICU_VERSION}-data-bin-l.zip" \
        -o /tmp/icu-data.zip && \
    echo "${ICU_DATA_SHA256}  /tmp/icu-data.zip" | sha256sum -c - && \
    unzip -p /tmp/icu-data.zip "icudt${ICU_VERSION%%.*}l.dat" > "$chrome_dir/icudtl.dat" && \
    rm /tmp/icu-data.zip && \
    mkdir -p /opt/chromium && ln -s "$chrome_dir/chrome" /opt/chromium/chrome && \
    chmod -R a+rX "$PLAYWRIGHT_BROWSERS_PATH"
ENV CHROME_BIN=/opt/chromium/chrome
RUN printf '%s\n' \
        '<?xml version="1.0"?>' \
        '<!DOCTYPE fontconfig SYSTEM "fonts.dtd">' \
        '<fontconfig>' \
        '  <alias>' \
        '    <family>sans-serif</family>' \
        '    <prefer><family>Roboto</family></prefer>' \
        '  </alias>' \
        '</fontconfig>' > /etc/fonts/local.conf && \
    fc-cache -f

COPY check-chromium.sh /opt/foundry/check-chromium.sh
RUN chmod 555 /opt/foundry/check-chromium.sh && /opt/foundry/check-chromium.sh

# Docker engine + CLI — keyring is fetched over HTTPS from Docker's CDN
# (trust anchored to download.docker.com TLS); apt verifies every package against it via signed-by.
# Docker's /gpg endpoint serves an ASCII-armored key; stored as .asc so apt reads it natively
# without a gpg --dearmor step. The bookworm codename is hardcoded to match the base image —
# Docker's repo errors on mismatch.
# This installs binaries only; the entrypoint starts rootless dockerd only for full-capability runs
# the operator has enabled nested Docker for (ADR 0110).
# Storage driver: the data-root is mounted on a named volume at runtime, giving the nested daemon
# a real ext4/overlayfs filesystem — fuse-overlayfs and /dev/fuse are not needed. The data-root
# path (/home/node/.local/share/docker) is pre-created owned by node so the per-run named volume
# inherits node ownership on first mount; otherwise Docker initialises the fresh volume as root
# and rootless dockerd (running as node) cannot chmod its own data-root and exits at startup.
# Security: all setuid binaries except newuidmap and newgidmap are stripped of the setuid bit;
# newuidmap/newgidmap (from uidmap) retain it because rootless dockerd needs them to write
# uid/gid maps for user-namespace setup.
RUN apt-get update && \
    apt-get install -y --no-install-recommends ca-certificates curl && \
    curl -fsSL https://download.docker.com/linux/debian/gpg \
        -o /usr/share/keyrings/docker-archive-keyring.asc && \
    chmod go+r /usr/share/keyrings/docker-archive-keyring.asc && \
    echo "deb [arch=$(dpkg --print-architecture) signed-by=/usr/share/keyrings/docker-archive-keyring.asc] https://download.docker.com/linux/debian bookworm stable" \
        > /etc/apt/sources.list.d/docker.list && \
    apt-get update && \
    apt-get install -y --no-install-recommends \
        docker-ce \
        docker-ce-cli \
        containerd.io \
        docker-buildx-plugin \
        docker-compose-plugin \
        docker-ce-rootless-extras \
        uidmap \
        slirp4netns \
        iproute2 \
        procps && \
    touch /etc/subuid /etc/subgid && \
    sed -i '/^node:/d' /etc/subuid && echo "node:100000:65536" >> /etc/subuid && \
    sed -i '/^node:/d' /etc/subgid && echo "node:100000:65536" >> /etc/subgid && \
    mkdir -p /home/node/.local/share/docker && chown -R node:node /home/node/.local && \
    find / -xdev -perm -4000 -type f ! -name newuidmap ! -name newgidmap -exec chmod u-s {} + && \
    rm -rf /var/lib/apt/lists/*

COPY entrypoint.sh /entrypoint.sh
RUN chmod 555 /entrypoint.sh

WORKDIR /workspace
RUN chown node:node /workspace

# No USER: the entrypoint starts as root only to render the root-owned
# /etc/claude-code/managed-settings.json, then drops to node via setpriv before any
# other work (ADR 0086). Foundry runs the container hardened (ADR 0088): capabilities dropped
# to the SETUID/SETGID that drop needs, no-new-privileges, and a read-only root filesystem with
# tmpfs at /tmp, /var/tmp and /etc/claude-code and anonymous volumes at /workspace and /home/node.
# Anything the image needs writable at runtime must live under one of those paths.

CMD ["echo", "foundry-worker image ready"]
