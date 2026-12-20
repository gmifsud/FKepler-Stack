package com.kepler.generic.reflect.analyse;

/**
 * Property set
 * 
 * @author KimShen
 *
 */
public interface Fields {

	/**
	 * Get the actual argument
	 * 
	 * @param source original argument
	 * @return actual argument
	 * @throws Exception
	 */
	public Object actual(Object source) throws Exception;
}
