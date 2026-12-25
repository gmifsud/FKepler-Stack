package com.kepler.header.impl;

import java.util.ArrayList;
import java.util.Collection;
import java.util.Collections;
import java.util.HashMap;
import java.util.Map;

import com.fasterxml.jackson.annotation.JsonProperty;
import com.kepler.config.PropertiesUtils;
import com.kepler.header.Headers;
import com.kepler.org.apache.commons.lang.StringUtils;
import com.kepler.org.apache.commons.lang.builder.ToStringBuilder;

/**
 * Not thread-safe
 * 
 * @author kim 2015-07-14
 */
public class LazyHeaders implements Headers {

	/**
	 * Default initial capacity
	 */
	private static final int CAPACITY = PropertiesUtils.get(LazyHeaders.class.getName().toLowerCase() + ".capacity", 1);

	private static final Collection<String> EMPTY_KEYS = Collections.unmodifiableCollection(new ArrayList<String>());

	private static final Map<String, String> EMPTY_MAP = Collections.unmodifiableMap(new HashMap<String, String>());

	private static final long serialVersionUID = 1L;

	private Map<String, String> headers;

	public LazyHeaders() {

	}

	/**
	 * Deep copy
	 * 
	 * @param headers
	 */
	public LazyHeaders(Headers headers) {
		// Not null and contains headers
		if (headers != null && headers.get() != null && !headers.get().isEmpty()) {
			// Deep copy
			this.headers = new HashMap<String, String>();
			this.headers.putAll(headers.get());
		}
	}

	/**
	 * Delegate
	 * 
	 * @param headers
	 */
	public LazyHeaders(@JsonProperty("headers") Map<String, String> headers) {
		// If empty, set to null (lazy)
		this.headers = (headers == null || headers.isEmpty()) ? null : headers;
	}

	private boolean initial(String key, String value) {
		if (this.headers == null) {
			// Initialise, assign and return
			(this.headers = new HashMap<String, String>(LazyHeaders.CAPACITY)).put(key, value);
			return true;
		} else {
			return false;
		}
	}

	@Override
	public LazyHeaders put(String key, String value) {
		if (!this.initial(key, value)) {
			this.headers.put(key, value);
		}
		return this;
	}

	public LazyHeaders put(Map<String, String> headers) {
		for (String key : headers.keySet()) {
			this.put(key, headers.get(key));
		}
		return this;
	}

	public LazyHeaders putIfAbsent(String key, String value) {
		if (!this.initial(key, value) && !this.headers.containsKey(key)) {
			this.headers.put(key, value);
		}
		return this;
	}

	@Override
	public String get(String key) {
		return this.headers == null ? null : this.headers.get(key);
	}

	public String get(String key, String def) {
		return StringUtils.defaultString(this.get(key), def);
	}

	public Map<String, String> get() {
		return this.headers == null ? LazyHeaders.EMPTY_MAP : this.headers;
	}

	public Collection<String> keys() {
		return this.headers == null ? LazyHeaders.EMPTY_KEYS : this.headers.keySet();
	}

	public LazyHeaders reset() {
		// Clear if present
		if (this.headers != null) {
			this.headers.clear();
		}
		return this;
	}

	public Headers delete(String key) {
		// Remove if present
		if (this.headers != null) {
			this.headers.remove(key);
		}
		return this;
	}

	public int length() {
		return this.headers == null ? 0 : this.headers.size();
	}

	public String toString() {
		return ToStringBuilder.reflectionToString(this);
	}
}
