package com.kepler.service;

import java.io.Serializable;

import com.kepler.host.impl.ServerHost;

/**
 * Service node
 * 
 * @author zhangjiehao 2015-11-09
 */
public interface ServiceInstance extends Serializable {

	public ServerHost host();

	public String service();

	public String version();

	public String catalog();

	public String versionAndCatalog();
}
