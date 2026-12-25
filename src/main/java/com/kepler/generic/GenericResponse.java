package com.kepler.generic;

/**
 * @author KimShen
 *
 */
public interface GenericResponse {

	/**
	 * Get the Response
	 * 
	 * @return
	 */
	public Object response();

	/**
	 * Whether the Response is valid
	 * 
	 * @return
	 */
	public boolean valid();
}
