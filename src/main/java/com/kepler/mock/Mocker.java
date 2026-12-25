package com.kepler.mock;

import com.kepler.protocol.Request;

/**
 * @author kim 2016-01-13
 */
public interface Mocker {

	public Object mock(Request request) throws Exception;
}
