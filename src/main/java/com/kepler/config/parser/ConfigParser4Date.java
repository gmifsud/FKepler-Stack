package com.kepler.config.parser;

import java.text.SimpleDateFormat;
import java.util.Date;

import com.kepler.KeplerLocalException;
import com.kepler.config.ConfigParser;
import com.kepler.config.PropertiesUtils;

/**
 * String -> Date parser
 * 
 * @author kim 2016-01-05
 */
public class ConfigParser4Date implements ConfigParser {

	/**
	 * Default format
	 */
	private static final String FORMAT = PropertiesUtils.get(ConfigParser4Date.class.getName().toLowerCase() + ".format", "yyyy-MM-dd hh:mm:ss");

	@Override
	public Object parse(Class<?> request, String config) {
		try {
			return new SimpleDateFormat(ConfigParser4Date.FORMAT).parse(config);
		} catch (Throwable throwable) {
			throw new KeplerLocalException(throwable);
		}
	}

	@Override
	public boolean support(Class<?> request) {
		return Date.class.equals(request);
	}
}
