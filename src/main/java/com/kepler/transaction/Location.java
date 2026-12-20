package com.kepler.transaction;

import java.io.Serializable;

/**
 * Rollback location
 * 
 * @author KimShen
 *
 */
public interface Location extends Serializable {

	/**
	 * Target method
	 * 
	 * @return
	 */
	public String method();

	/**
	 * Target handler class
	 * 
	 * @return
	 */
	public Class<?> clazz();
}
