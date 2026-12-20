package com.kepler.header.impl;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.config.PropertiesUtils;
import com.kepler.header.Headers;

/**
 * @author KimShen
 *
 */
public class UserContext {

	/**
	 * Header.key used for propagation
	 */
	private static final String KEY = PropertiesUtils.get(UserContext.class.getName().toLowerCase() + ".key", "user");

	private static final String DEF = PropertiesUtils.get(UserContext.class.getName().toLowerCase() + ".key", null);

	private static final Log LOGGER = LogFactory.getLog(UserContext.class);

	public static String get() {
		// Use DEF if the context holds no user info
		return UserContext.get(UserContext.DEF);
	}

	public static String get(String def) {
		Headers headers = ThreadHeaders.HEADERS.get();
		return headers != null ? headers.get(UserContext.KEY, def) : def;
	}

	public static void set(String user) {
		Headers headers = ThreadHeaders.HEADERS.get();
		// Set the user if the context has Headers
		if (headers != null) {
			headers.put(UserContext.KEY, user);
		} else {
			UserContext.LOGGER.warn("Can not set [user=" + user + "] for headers(null)");
		}
	}
}
