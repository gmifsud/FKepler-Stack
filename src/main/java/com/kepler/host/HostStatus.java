package com.kepler.host;

import java.io.Serializable;
import java.util.Map;

/**
 * @author kim
 *
 * 2016-03-07
 */
public interface HostStatus extends Serializable {

	public String getSid();

	public String getPid();

	public String getHost();
	
	public String getPort();

	public String getGroup();
	
	public String getApplication();

	public Map<String, Object> getStatus();
}
