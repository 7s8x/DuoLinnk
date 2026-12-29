#!/bin/zsh
set -eu
cd "${0:A:h}"
mkdir -p .build
swiftc Sources/DuoLink/{AppText,Preferences,Engine,Storage,Scan,Maintenance,Store}.swift Tests/DuoLinkTests/EngineTests.swift -module-cache-path "$PWD/.build/localcache" -o .build/EngineTests
.build/EngineTests
