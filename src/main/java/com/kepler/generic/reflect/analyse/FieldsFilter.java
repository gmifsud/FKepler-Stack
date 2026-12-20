package com.kepler.generic.reflect.analyse;

/**
 * Property set filter
 * 
 * @author KimShen
 *
 */
public interface FieldsFilter {

	/**
	 * Whether the given Class meets the property set criteria
	 * 
	 * @param clazz
	 * @return 
	 */
	public boolean filter(Class<?> clazz);
}
