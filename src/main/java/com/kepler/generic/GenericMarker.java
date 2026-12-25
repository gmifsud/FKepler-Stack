package com.kepler.generic;

import com.kepler.header.Headers;

/**
 * Generic proxy marker
 * 
 * @author KimShen
 *
 */
public interface GenericMarker {

	/**
	 * Mark as using generic invocation
	 * 
	 * @param headers
	 * @return
	 */
	public Headers mark(Headers headers);
}
