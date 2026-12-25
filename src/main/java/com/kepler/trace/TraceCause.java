package com.kepler.trace;

import java.io.Serializable;

import com.kepler.service.Service;

/**
 * @author KimShen
 *
 */
public interface TraceCause extends Serializable {

	/**
	 * Time of occurrence
	 * 
	 * @return
	 */
	public long timestamp();

	/**
	 * Service that caused the exception
	 * 
	 * @return
	 */
	public Service service();

	/**
	 * Method that caused the exception
	 * 
	 * @return
	 */
	public String method();

	/**
	 * Cause
	 * 
	 * @return
	 */
	public String cause();

	public String trace();
}
