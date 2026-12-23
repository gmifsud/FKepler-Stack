#!/usr/bin/env bash
# Measures the Java-to-Java performance baseline. See docs/dotnet-port/performance.md.
# Needs an idle machine and takes about three minutes. Build first: oracle.sh build
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
logs="$(mktemp -d)"
mkdir "$logs/data"
runs=3
warm_seconds=10
measure_seconds=10
pids=()
trap 'kill "${pids[@]}" 2>/dev/null; rm -rf "$logs"' EXIT

ready() {
	for _ in $(seq 240); do
		grep -q '^READY' "$1" && return
		sleep 0.25
	done
	echo "Not ready: $1" >&2
	exit 1
}

"$here/oracle.sh" run zk "$logs/data" 0 >"$logs/zk" 2>/dev/null &
pids+=($!)
ready "$logs/zk"
zookeeper="-Dcom.kepler.zookeeper.zkfactory.host=127.0.0.1:$(sed -n 's/^READY //p' "$logs/zk")"

"$here/oracle.sh" run "$zookeeper" -Dcom.kepler.host.impl.serverhost.port=13100 provider >"$logs/provider" 2>/dev/null &
pids+=($!)
ready "$logs/provider"

# The heavy load first, so that the provider is compiled before the single-caller runs
for callers in 32 1; do
	for _ in $(seq "$runs"); do
		"$here/oracle.sh" run "$zookeeper" -Dcom.kepler.host.impl.serverhost.port=13200 \
			bench "$callers" "$warm_seconds" "$measure_seconds" 2>"$logs/client" | grep -E '^(JVM|BENCH)' || {
			tail -20 "$logs/client" >&2
			exit 1
		}
	done
done
