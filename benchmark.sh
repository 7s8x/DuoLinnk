#!/bin/zsh
set -eu
cd "${0:A:h}"
mkdir -p .build
swiftc -O -parse-as-library Sources/DuoLinnk/{AppText,Engine,Storage,Scan,Maintenance,Store}.swift Tests/Benchmark.swift -module-cache-path "$PWD/.build/localcache" -o .build/Benchmark
root=$(mktemp -d /private/tmp/DuoBench.XXXXXXXX)
echo "$root"
.build/Benchmark "$root" --prepare
