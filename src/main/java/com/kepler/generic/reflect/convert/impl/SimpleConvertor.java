package com.kepler.generic.reflect.convert.impl;

import java.util.Collection;

import com.kepler.KeplerValidateException;
import com.kepler.generic.reflect.analyse.FieldsAnalyser;
import com.kepler.generic.reflect.convert.Convertor;

/**
 * @author zhangjiehao
 *
 */
public abstract class SimpleConvertor implements Convertor {

	@Override
	public Object convert(Object source, Class<?> expect, Class<?>[] extension, FieldsAnalyser analyser) throws Exception {
		// Guard case, return directly if the type is compatible
		if (expect.isAssignableFrom(source.getClass())) {
			return source;
		}
		// Convert the argument
		Object source_convert = this.convertSource(source, expect);
		return this.doConvert(source_convert, expect, extension, analyser);
	}

	/**
	 * Extract the argument from a collection
	 * 
	 * @param source request argument
	 * @param expect expected type
	 * @return
	 */
	private Object convertSource(Object source, Class<?> expect) {
		// Guard case1: Array
		if (source.getClass().isArray()) {
			return Object[].class.cast(source)[0];
		}
		// Guard case2: Collection
		if (Collection.class.isAssignableFrom(source.getClass())) {
			Collection<?> source_collection = Collection.class.cast(source);
			if (source_collection.isEmpty()) {
				throw new KeplerValidateException("Invalid data for arg: " + expect);
			} else {
				return source_collection.iterator().next();
			}
		}
		return source;
	}

	protected abstract Object doConvert(Object source, Class<?> expect, Class<?>[] extension, FieldsAnalyser analyser) throws Exception;
}
