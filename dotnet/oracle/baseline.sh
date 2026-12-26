#!/usr/bin/env bash
# Measures Java to Java, then .NET to .NET, under the same load. "observed" is .NET with OpenTelemetry. See docs/dotnet-port/performance.md.
# Needs an idle machine and takes about three minutes for each. Build first:
#   oracle.sh build
#   dotnet build -c Release bench/Kepler.Bench
#
#   baseline.sh [java] [net] [observed]     the first two by default
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
logs="$(mktemp -d)"
mkdir "$logs/data"
runs=3
warm_seconds=10
measure_seconds=10
stacks=("${@:-java}")
if [ $# -eq 0 ]; then
	stacks+=(net)
fi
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

address="${zookeeper##*=}"
# Each stack finds only its own provider
java_root="-Dcom.kepler.zookeeper.zkcontext.root=/java"
bench="$here/../bench/Kepler.Bench"

provider() {
	case "$1" in
	java) exec "$here/oracle.sh" run "$zookeeper" "$java_root" -Dcom.kepler.host.impl.serverhost.port=13100 provider ;;
	net) exec dotnet "$bench/bin/Release/net10.0/Kepler.Bench.dll" provider "$address" 13300 ;;
	observed) exec dotnet "$bench/bin/Release/net10.0/Kepler.Bench.dll" provider "$address" 13300 observed ;;
	esac
}

client() {
	local stack="$1"
	shift
	case "$stack" in
	java) "$here/oracle.sh" run "$zookeeper" "$java_root" -Dcom.kepler.host.impl.serverhost.port=13200 bench "$@" ;;
	net) dotnet "$bench/bin/Release/net10.0/Kepler.Bench.dll" bench "$address" "$@" ;;
	observed) dotnet "$bench/bin/Release/net10.0/Kepler.Bench.dll" bench "$address" "$@" observed ;;
	esac
}

for stack in "${stacks[@]}"; do
	echo "== $stack to $stack"
	provider "$stack" >"$logs/provider" 2>"$logs/provider.err" &
	running=$!
	pids+=("$running")
	ready "$logs/provider"

	# The heavy load first, so that the provider is compiled before the single-caller runs
	for callers in 32 1; do
		for _ in $(seq "$runs"); do
			client "$stack" "$callers" "$warm_seconds" "$measure_seconds" 2>"$logs/client" | grep -E '^(JVM|CLR|BENCH)' || {
				tail -20 "$logs/client" >&2
				exit 1
			}
		done
	done

	# Only one stack is measured at a time
	kill "$running"
	while kill -0 "$running" 2>/dev/null; do sleep 0.2; done
done
