package com.kepler.generic.reflect.convert;

import com.kepler.generic.reflect.analyse.FieldsAnalyser;

/**
 * Converter
 * 
 * @author KimShen
 *
 */
public interface Convertor {

	/**
	 * @param source original argument
	 * @param expect expected type
	 * @param extension extension info
	 * @param analyser analyser, used for callbacks
	 * @return actual argument
	 * @throws Exception
	 */
	public Object convert(Object source, Class<?> expect, Class<?>[] extension, FieldsAnalyser analyser) throws Exception;

	/**
	 * Whether conversion of this type is supported
	 * 
	 * @param clazz
	 * @return
	 */
	public boolean support(Class<?> clazz);

	/**
	 * Priority
	 * 
	 * @return
	 */
	public int sort();
}
