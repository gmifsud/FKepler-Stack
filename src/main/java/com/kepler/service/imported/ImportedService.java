package com.kepler.service.imported;

import java.io.Serializable;

import com.kepler.host.Host;
import com.kepler.service.Service;

/**
 * Service dependency 
 *
 * @author kim
 *
 * 2016-03-04
 */
public class ImportedService implements Serializable {

	private static final long serialVersionUID = 1L;

	private final String sid;

	private final String name;

	private final String group;

	private final String service;

	private final String versionAndCatalog;

	/**
	 * @param host instance of the dependent (consuming) service
	 * @param service service depended upon
	 */
	public ImportedService(Host host, Service service) {
		this.sid = host.sid();
		this.name = host.name();
		this.group = host.group();
		this.service = service.service();
		this.versionAndCatalog = service.versionAndCatalog();
	}

	/**
	 * SID of the dependent service instance
	 * 
	 * @return
	 */
	public String sid() {
		return this.sid;
	}

	/**
	 * Name of the dependent service instance
	 * 
	 * @return
	 */
	public String name() {
		return this.name;
	}

	/**
	 * Group of the dependent service instance
	 * 
	 * @return
	 */
	public String group() {
		return this.group;
	}

	/**
	 * Service depended upon
	 * 
	 * @return
	 */
	public String service() {
		return this.service;
	}

	/**
	 * Version of the service depended upon
	 * 
	 * @return
	 */
	public String versionAndCatalog() {
		return this.versionAndCatalog;
	}
}
