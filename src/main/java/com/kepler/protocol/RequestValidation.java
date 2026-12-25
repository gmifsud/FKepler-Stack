package com.kepler.protocol;

import com.kepler.KeplerValidateException;

/**
 * Request argument validation
 * 
 * @author kim 2015-10-30
 */
public interface RequestValidation {
	
	public Object[] valid(Object[] args) throws KeplerValidateException;

	public Request valid(Request request) throws KeplerValidateException;

	public Scope scope();

	/**
	 * Scope
	 * 
	 * @author kim
	 *
	 * 2016-02-18
	 */
	public enum Scope {

		ALL, CLIENT, SERVICE;
	}
}
