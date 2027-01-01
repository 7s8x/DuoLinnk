#!/bin/zsh
set -eu
cd "${0:A:h}"
mkdir -p .build
swiftc Sources/DuoLinnk/{AppText,Preferences,Engine,LinkEngine,CopyEngine,Incremental,Rsync,TransferStore,Storage,Scan,Maintenance,Store}.swift Tests/DuoLinnkTests/EngineTests.swift -module-cache-path "$PWD/.build/localcache" -o .build/EngineTests
.build/EngineTests
