package com.kepler.router.filter;

import java.util.List;

import com.kepler.host.Host;
import com.kepler.protocol.Request;

/**
 * Filter
 * 
 * @author zhangjiehao 2015-09-07
 */
public interface HostFilter {

	public List<Host> filter(Request request, List<Host> hosts);
}
