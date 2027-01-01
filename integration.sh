#!/bin/zsh
set -eu
cd "${0:A:h}"
mkdir -p .build
sed '/^@main struct DuoLinnkApp/,/^}/d' Sources/DuoLinnk/App.swift > .build/IntegrationShell.swift
swiftc -parse-as-library -module-cache-path "$PWD/.build/localcache" .build/IntegrationShell.swift Sources/DuoLinnk/{AppText,Preferences,Engine,LinkEngine,CopyEngine,Incremental,Rsync,TransferStore,Storage,Scan,Maintenance,Store,Settings,SystemIntegration,Model,LinkWorkspace,CopyWorkspace,CopyPage,CopyHistory,Query,Creation,LinkViews,History}.swift Tests/Integration.swift -o .build/Integration
root=$(mktemp -d /private/tmp/DuoFinder.XXXXXXXX)
echo "$root"
.build/Integration "$root"
