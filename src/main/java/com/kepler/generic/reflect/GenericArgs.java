package com.kepler.generic.reflect;

import java.io.Serializable;

/**
 * Generic argument wrapper
 * 
 * @author KimShen
 *
 */
public interface GenericArgs extends Serializable {

	/**
	 * Get the actual Class
	 * 
	 * @return
	 * @throws Exception
	 */
	public Class<?>[] classes() throws Exception;

	/**
	 * Get the actual arguments
	 * 
	 * @return
	 */
	public Object[] args();

	public boolean guess();
}
