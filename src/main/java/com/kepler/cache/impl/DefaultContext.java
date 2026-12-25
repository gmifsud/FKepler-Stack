package com.kepler.cache.impl;

import java.lang.reflect.Method;
import java.util.HashMap;
import java.util.Map;
import java.util.concurrent.atomic.AtomicLong;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.util.StringUtils;

import com.kepler.cache.Cache;
import com.kepler.cache.CacheContext;
import com.kepler.cache.CacheExpired;
import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.service.Imported;
import com.kepler.service.Service;

/**
 * @author KimShen
 *
 */
public class DefaultContext implements Imported, CacheContext, CacheExpired {

	/**
	 * Config format
	 * 
	 * [method-1,10][method-2,15]
	 */
	private static final String METHOD_KEY = DefaultContext.class.getName().toLowerCase() + ".methods";

	private static final String METHOD_DEF = "";

	private static final Log LOGGER = LogFactory.getLog(DefaultContext.class);

	private final Map<Service, Caches> caches = new HashMap<Service, Caches>();

	/**
	 * Null Object for services without caching enabled
	 */
	private final Cache empty = new EmptyCache();

	private final Profile profile;

	public DefaultContext(Profile profile) {
		super();
		this.profile = profile;
	}

	@Override
	public void subscribe(Service service) throws Exception {
		try {
			// Preload the caches for the Service
			this.caches.put(service, new Caches(service, PropertiesUtils.profile(DefaultContext.METHOD_KEY, this.profile.profile(service), DefaultContext.METHOD_DEF)));
		} catch (ClassNotFoundException | NoClassDefFoundError e) {
			DefaultContext.LOGGER.warn("Class not found: " + service.service());
		}
	}

	public void unsubscribe(Service service) throws Exception {
		this.caches.remove(service);
	}

	@Override
	public boolean expired(Service service, String method) {
		return this.caches.get(service).get(method).invalid();
	}

	@Override
	public void set(Service service, String method, Object response) {
		this.caches.get(service).get(method).set(response);
	}

	@Override
	public Cache get(Service service, String method) {
		return this.caches.get(service).get(method);
	}

	/**
	 * Empty Cache
	 * 
	 * @author KimShen
	 *
	 */
	private class EmptyCache implements Cache {

		@Override
		public Object get() {
			return null;
		}

		@Override
		public Object set(Object response) {
			return null;
		}

		@Override
		public boolean expired() {
			return true;
		}

		@Override
		public boolean invalid() {
			return false;
		}
	}

	/**
	 * @author KimShen
	 *
	 */
	private class DefaultCache implements Cache {

		private final AtomicLong count = new AtomicLong();

		private final Service service;

		private final String method;

		private final long max;

		volatile private Object response;

		public DefaultCache(Service service, String method, long max) {
			super();
			this.max = max;
			this.method = method;
			this.service = service;
			// Force expiry on first use
			this.invalid();
		}

		@Override
		public Object get() {
			// Decrement the remaining-use count
			this.count.getAndDecrement();
			return this.response;
		}

		@Override
		public Object set(Object response) {
			DefaultContext.LOGGER.info("Reset cache for: " + this.service + " [" + this.method + "] (Warning: ignore override method)");
			// Reset the counter
			this.count.set(this.max);
			return this.response = response;
		}

		@Override
		public boolean expired() {
			// A remaining-use count <= 0 means expired
			return this.count.get() <= 0;
		}

		@Override
		public boolean invalid() {
			// Set to the minimum value to force expiry on the next call
			this.count.set(Long.MIN_VALUE);
			return true;
		}
	}

	/**
	 * Cache collection per Servce-method
	 * 
	 * @author KimShen
	 *
	 */
	private class Caches {

		/**
		 * Key=Method, Value=Cache
		 */
		private final Map<String, Cache> caches = new HashMap<String, Cache>();

		/**
		 * Parse config
		 * 
		 * @param config
		 * @throws Exception 
		 */
		private Caches(Service service, String config) throws Exception {
			// Pattern [test1,1][test2,2]
			Matcher matcher = Pattern.compile("(\\[(.*?),(.*?)\\])").matcher(config);
			Class<?> clazz = Class.forName(service.service());
			while (matcher.find()) {
				String method = matcher.group(2);
				String max = matcher.group(3);
				try {
					Method actual = clazz.getMethod(method, new Class<?>[] {});
					if (!actual.getReturnType().equals(void.class)) {
						DefaultContext.LOGGER.info("Prepare cache: [method=" + method + "][max=" + max + "]");
						// Empty means the maximum value
						this.caches.put(method, new DefaultCache(service, method, StringUtils.isEmpty(max) ? Long.MAX_VALUE : Long.valueOf(max)));
					} else {
						DefaultContext.LOGGER.warn("Method " + method + " can not return void");
					}
				} catch (NoSuchMethodException e) {
					DefaultContext.LOGGER.warn("Service " + service + " can not found method: public * " + method + "()");
				}
			}
		}

		/**
		 * Get the cache for the given method
		 * 
		 * @param method
		 * @return EmptyCache if caching is not enabled for the method
		 */
		public Cache get(String method) {
			Cache cache = this.caches.get(method);
			return cache != null ? cache : DefaultContext.this.empty;
		}
	}
}
