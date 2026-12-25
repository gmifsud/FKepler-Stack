package com.kepler.service;

/**
 * @author kim 2015-07-10
 */
public interface Imported {

	public void subscribe(Service service) throws Exception;

	public void unsubscribe(Service service) throws Exception;
}
