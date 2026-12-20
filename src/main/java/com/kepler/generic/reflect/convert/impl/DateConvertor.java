package com.kepler.generic.reflect.convert.impl;

import java.text.SimpleDateFormat;
import java.util.Date;

import com.kepler.config.PropertiesUtils;
import com.kepler.generic.reflect.analyse.FieldsAnalyser;
import com.kepler.generic.reflect.convert.ConvertorPriority;
import com.kepler.org.apache.commons.lang.math.NumberUtils;

/**
 * @author KimShen
 *
 */
public class DateConvertor extends SimpleConvertor {

	/**
	 * Date format
	 */
	private static final String FORMAT = PropertiesUtils.get(DateConvertor.class.getName().toLowerCase() + ".format", "yyyy-MM-dd HH:mm:ss");

	@Override
	public Object doConvert(Object source, Class<?> expect, Class<?>[] extension, FieldsAnalyser analyser) throws Exception {
		// If Source is a Long use new Date(long), otherwise parse the string with the format
		if (source.getClass() == Long.class || source.getClass() == long.class) {
			return new Date(Long.class.cast(source));
		} else if(source.getClass() == Integer.class || source.getClass() == int.class) {
            return new Date(Integer.class.cast(source).longValue());
        } else if (source.getClass() == String.class && NumberUtils.isNumber((String)source)) {
			return new Date(Long.parseLong((String) source));
		} else {
			return new SimpleDateFormat(DateConvertor.FORMAT).parse(source.toString());
		}
	}

	@Override
	public boolean support(Class<?> clazz) {
		return Date.class.equals(clazz);
	}

	public int sort() {
		return ConvertorPriority.HIGH.priority();
	}
}
