package com.kepler.failure;

/**
 * Stable codes that a failure carries in Coded.code(). They are part of the wire contract, so a value never changes. The
 * vocabulary is shared with the .NET port (docs/dotnet-port/spec.md, Failure model), which defines more codes than Java sends.
 */
public final class FailureCode {

	/**
	 * The service failed with an exception it does not declare, or its result could not be encoded
	 */
	public static final String INTERNAL = "INTERNAL";

	/**
	 * Unknown service or method
	 */
	public static final String NOT_FOUND = "NOT_FOUND";

	/**
	 * The arguments break a rule or do not fit the method
	 */
	public static final String INVALID_ARGUMENT = "INVALID_ARGUMENT";

	private FailureCode() {
	}
}
