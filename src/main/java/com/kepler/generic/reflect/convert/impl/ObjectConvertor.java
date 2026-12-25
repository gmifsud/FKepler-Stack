package com.kepler.generic.reflect.convert.impl;

import com.kepler.generic.reflect.analyse.FieldsAnalyser;
import com.kepler.generic.reflect.convert.Convertor;
import com.kepler.generic.reflect.convert.ConvertorPriority;

/**
 * @author KimShen
 *
 */
public class ObjectConvertor implements Convertor {

	@Override
	public Object convert(Object source, Class<?> expect, Class<?>[] extension, FieldsAnalyser analyser) throws Exception {
		// Get the Fields for the object's actual type
		return analyser.get(extension.length != 0 ? extension[0] : expect).actual(source);
	}

	@Override
	public boolean support(Class<?> clazz) {
		// Not built-in (java)
		return !clazz.getName().startsWith("java");
	}

	public int sort() {
		return ConvertorPriority.LOW.priority();
	}
}
