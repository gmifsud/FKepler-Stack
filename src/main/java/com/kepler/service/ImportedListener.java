package com.kepler.service;

/**
 * Node change notifications
 * 
 * @author zhangjiehao 2015-11-09
 */
public interface ImportedListener {

	public void add(ServiceInstance instance) throws Exception;

	public void delete(ServiceInstance instance) throws Exception;

	/**
	 * @param current
	 * @param newInstance
	 * @throws Exception
	 */
	public void change(ServiceInstance current, ServiceInstance newInstance) throws Exception;
}