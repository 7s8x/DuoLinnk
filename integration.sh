#!/bin/zsh
set -eu
cd "${0:A:h}"
mkdir -p .build
sed '/^@main struct DuoLinkApp/,/^}/d' Sources/DuoLink/App.swift > .build/IntegrationShell.swift
swiftc -parse-as-library -module-cache-path "$PWD/.build/localcache" .build/IntegrationShell.swift Sources/DuoLink/{AppText,Preferences,Engine,Storage,Scan,Maintenance,Store,Settings,SystemIntegration,Model,Query,Creation,History}.swift Tests/Integration.swift -o .build/Integration
root=$(mktemp -d /private/tmp/DuoFinder.XXXXXXXX)
echo "$root"
.build/Integration "$root"
