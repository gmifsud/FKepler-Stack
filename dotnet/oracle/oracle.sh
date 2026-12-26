#!/usr/bin/env bash
# The Java side of the interoperability tests.
#
#   oracle.sh build                                    compile Kepler and the oracle
#   oracle.sh run [-Dkey=value ...] <command> [args]   run zk <dir> <port> | provider | table | generics | once | load | bench | props | codec | nodes | entries | push | contract <file> <class>... | hop first/last | chain
#
# JAVA_HOME selects the JDK (8, 11, 17 or 21).
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../.." && pwd)"
target="$here/target"
java="${JAVA_HOME:?Set JAVA_HOME to a JDK, 8 to 21}/bin"

build() {
	rm -rf "$target"
	mkdir -p "$target/classes"
	# A separate output directory keeps this apart from the root module's own build
	mvn -B -q -f "$root/pom.xml" -DskipTests compile dependency:build-classpath -Dmdep.outputFile="$target/classpath.tmp"
	cp -r "$root/target/classes" "$target/kepler"
	# Kepler reads parameter names from debug information, for generic calls with named arguments
	"$java/javac" -nowarn -g -encoding UTF-8 -cp "$target/kepler:$(cat "$target/classpath.tmp")" -d "$target/classes" "$here"/src/oracle/*.java "$here/../src/Kepler.ContractCheck/ContractText.java"
	cp "$here"/resources/* "$target/classes/"
	# Last, so that its presence means the build is complete
	mv "$target/classpath.tmp" "$target/classpath"
}

case "${1:-}" in
build)
	build
	;;
run)
	shift
	# Loopback only: a Java provider decodes any class it is sent, before it checks who is calling (SEC-001, SEC-002)
	flags=(-Dcom.kepler.connection.impl.defaultserver.binding=127.0.0.1 -Dcom.kepler.host.impl.serverhost.pattern=lo)
	# JDK 9+ needs java.lang opened. See docs/build-and-run.md
	if [ ! -e "$JAVA_HOME/jre/lib/rt.jar" ]; then
		flags+=(--add-opens java.base/java.lang=ALL-UNNAMED --add-opens java.base/java.math=ALL-UNNAMED --add-opens java.sql/java.sql=ALL-UNNAMED)
	fi
	while [[ "${1:-}" == -D* ]]; do
		flags+=("$1")
		shift
	done
	main=oracle.Main
	if [ "${1:-}" = contract ]; then
		main=ContractText
		shift
	fi
	exec "$java/java" "${flags[@]}" -cp "$target/classes:$target/kepler:$(cat "$target/classpath")" "$main" "$@"
	;;
*)
	sed -n '2,8p' "$0" >&2
	exit 2
	;;
esac
