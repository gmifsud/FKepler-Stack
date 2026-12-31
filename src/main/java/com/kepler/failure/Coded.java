package com.kepler.failure;

/**
 * An exception that can carry a stable code (see FailureCode) to the caller. The four exceptions that RemoteFailures creates each have
 * the field themselves. It is not in KeplerException, because Hessian merges fields with the same name: an application's exception that
 * extends KeplerException and has a field "code" would lose its value.
 */
public interface Coded {

	/**
	 * Null for a failure that arose on this side, and for one from a provider that does not send codes
	 */
	public String code();

	public Coded code(String code);
}
