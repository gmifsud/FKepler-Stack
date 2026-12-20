package com.kepler.generic.impl;

import com.kepler.generic.GenericMarker;
import com.kepler.generic.reflect.impl.DefaultDelegate;
import com.kepler.header.Headers;

/**
 * @author KimShen
 *
 */
public class DefaultMarker implements GenericMarker {

	@Override
	public Headers mark(Headers headers) {
		// Generic marker; KEY position not changed, for compatibility
		return headers.put(DefaultDelegate.DELEGATE_KEY, DefaultDelegate.DELEGATE_VAL);
	}
}
