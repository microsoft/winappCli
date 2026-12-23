#!/usr/bin/env bash
# Pinned tools for the Linux jobs: Copilot CLI (exact npm version) and age (release tarball, sha256-checked).
set -euo pipefail
npm install -g --silent @github/copilot@1.0.124 > /dev/null 2>&1
curl -fsSL -o /tmp/age.tgz https://github.com/FiloSottile/age/releases/download/v1.4.0/age-v1.4.0-linux-amd64.tar.gz
echo "63d2f666efd5456eff86c956449ecb322f2b6eb6c5a5af4714ebb318650867cd  /tmp/age.tgz" | sha256sum -c --quiet
tar -xzf /tmp/age.tgz -C /tmp
sudo install -m 0755 /tmp/age/age /tmp/age/age-keygen /usr/local/bin/
echo "tools: copilot $(copilot --no-auto-update --version | head -n1 | grep -oE '[0-9.]+' | head -n1), age $(age --version)"
