package com.kepler.generic;

/**
 * @author KimShen
 *
 */
public interface GenericResponseFactory {

	/**
	 * Get a valid generic response
	 * 
	 * @param response
	 * @return
	 */
	public GenericResponse response(Object response);

	/**
	 * Get an invalid generic response
	 * 
	 * @return
	 */
	public GenericResponse unvalid();
}
