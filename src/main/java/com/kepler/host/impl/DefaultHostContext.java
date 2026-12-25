package com.kepler.host.impl;

import java.util.HashMap;
import java.util.List;
import java.util.Map;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerRoutingException;
import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.connection.Connects;
import com.kepler.host.Host;
import com.kepler.host.Hosts;
import com.kepler.host.HostsContext;
import com.kepler.protocol.Request;
import com.kepler.router.Router;
import com.kepler.router.Routing;
import com.kepler.router.filter.HostFilter;
import com.kepler.router.routing.Routings;
import com.kepler.service.Service;

/**
 * @author kim 2015-07-09
 */
public class DefaultHostContext implements HostsContext, Router {

	public static final String ROUTING_KEY = DefaultHostContext.class.getName().toLowerCase() + ".routing";

	/**
	 * Default routing strategy
	 */
	private static final String ROUTING_DEF = PropertiesUtils.get(DefaultHostContext.ROUTING_KEY, Routing.NAME);

	private static final Log LOGGER = LogFactory.getLog(DefaultHostContext.class);

	/**
	 * Service-to-host mapping
	 */
	private final Map<Service, Hosts> hosts = new HashMap<Service, Hosts>();

	private final HostFilter filter;

	private final Routings routings;

	/**
	 * Reconnect
	 */
	private final Connects connects;

	private final Profile profile;

	public DefaultHostContext(Connects connects, HostFilter filter, Profile profile, Routings routings) throws Exception {
		super();
		this.filter = filter;
		this.profile = profile;
		this.routings = routings;
		this.connects = connects;
	}

	private Hosts create(Service service, Hosts hosts) {
		// Lock on Hosts
		synchronized (this.hosts) {
			// Double check: return if present, otherwise Put
			if (this.hosts.containsKey(service)) {
				// Return Hosts
				return this.hosts.get(service);
			} else {
				this.hosts.put(service, hosts);
				return hosts;
			}
		}
	}

	public Hosts getOrCreate(Service service) {
		Hosts hosts = this.hosts.get(service);
		return hosts != null ? hosts : this.create(service, new DefaultHosts(service));
	}

	@Override
	public void ban(Host host) {
		synchronized (this.hosts) {
			boolean baned_all = false;
			for (Service service : this.hosts.keySet()) {
				Hosts hosts = this.hosts.get(service);
				// Strict ordering: hosts.ban(host) must always be called
				boolean baned_each = hosts.ban(host);
				if (baned_each) {
					DefaultHostContext.LOGGER.info("Ban. [service=" + service + "][host=" + host.address() + "][pid=" + host.pid() + "]");
				}
				// If any Host Ban succeeds, mark Baned = True.
				baned_all = baned_each || baned_all;
			}
			// Try to reconnect if Ban succeeded for any service in Hosts
			if (baned_all) {
				this.connects.put(host);
			}
		}
	}

	public void active(Host host) {
		synchronized (this.hosts) {
			for (Service service : this.hosts.keySet()) {
				Hosts hosts = this.hosts.get(service);
				hosts.active(host);
				DefaultHostContext.LOGGER.info("Active. [service=" + service + "][host=" + host.address() + "][pid=" + host.pid() + "]");
			}
		}
	}

	public void remove(Host host, Service service) {
		synchronized (this.hosts) {
			Hosts hosts = this.hosts.get(service);
			hosts.remove(host);
			DefaultHostContext.LOGGER.info("Remove. [service=" + service + "][host=" + host.address() + "][pid=" + host.pid() + "]");
		}
	}

	// Read-only (by convention)
	public Map<Service, Hosts> hosts() {
		return this.hosts;
	}

	public Host host(Request request) {
		Routing routing = this.routings.get(PropertiesUtils.profile(this.profile.profile(request.service()), DefaultHostContext.ROUTING_KEY, DefaultHostContext.ROUTING_DEF));
		return routing.route(request, this.hosts(request));
	}

	// Read-only (by convention)
	public List<Host> hosts(Request request) {
		Hosts hosts = this.getOrCreate(request.service());
		// Request.header(Host.TAG_KEY, Host.TAG_DEF)), get the Tag, defaulting to "" if absent
		String tag = request.get(Host.TAG_KEY, Host.TAG_DEF);
		List<Host> matched = hosts.tags(tag);
		// With neither main hosts nor a matching tag, fail early
		if (matched.isEmpty() && hosts.main().isEmpty()) {
			throw new KeplerRoutingException("None service for " + request.service() + " with tag " + tag);
		}
		// Get the Host list for the Tag, falling back to the Main list if absent
		return this.valid(request, this.filter.filter(request, matched.isEmpty() ? hosts.main() : matched));
	}

	private List<Host> valid(Request request, List<Host> hosts) {
		if (hosts.isEmpty()) {
			throw new KeplerRoutingException("None service for " + request.service());
		}
		return hosts;
	}
}
