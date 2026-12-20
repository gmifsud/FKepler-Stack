package com.kepler.invoker.forkjoin.impl;

import java.util.Collection;
import java.util.Map;

import com.kepler.invoker.forkjoin.Joiner;

/**
 * @author kim 2016-01-16
 */
public class Joiner4Complex implements Joiner {

	public static final String NAME = "complex";

	@SuppressWarnings("unchecked")
	private Object add(Object current, Object joined) {
		Collection.class.cast(current).addAll(Collection.class.cast(joined));
		return current;
	}

	@SuppressWarnings("unchecked")
	private Object put(Object current, Object joined) {
		Map.class.cast(current).putAll(Map.class.cast(joined));
		return current;
	}

	@Override
	public Object join(Object current, Object joined) {
		// Guard case, if Joined result is Null, do nothing
		if (joined == null) {
			return current;
		}
		// If a Collection, call Add, otherwise Put. If Current is Null, return the new value directly
		return current != null ? Collection.class.isAssignableFrom(joined.getClass()) ? this.add(current, joined) : this.put(current, joined) : joined;
	}

	@Override
	public String name() {
		return Joiner4Complex.NAME;
	}
}
