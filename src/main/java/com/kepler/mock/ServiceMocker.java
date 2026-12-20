package com.kepler.mock;

/**
 * @author kim 2016-01-13
 */
public interface ServiceMocker extends Mocker {

	/**
	 * Service supported by this Mock
	 * 
	 * @return
	 */
	public Class<?> support();
}
