package com.kepler.invoker.impl;

import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.atomic.AtomicInteger;

import com.kepler.KeplerLocalException;
import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.invoker.Invoker;
import com.kepler.protocol.Request;
import com.kepler.service.Imported;
import com.kepler.service.Service;

/**
 * @author kim
 *
 * 2016-02-05
 */
public class MainInvoker implements Imported, Invoker {

	/**
	 * Threshold
	 */
	public static final String THRESHOLD_KEY = MainInvoker.class.getName().toLowerCase() + ".threshold";

	/**
	 * Whether flow control is enabled
	 */
	public static final String THRESHOLD_ENABLED_KEY = MainInvoker.class.getName().toLowerCase() + ".threshold_enabled";

	private static final int THRESHOLD_DEF = PropertiesUtils.get(MainInvoker.THRESHOLD_KEY, Integer.MAX_VALUE);

	private static final boolean THRESHOLD_ENABLED_DEF = PropertiesUtils.get(MainInvoker.THRESHOLD_ENABLED_KEY, false);

	/**
	 * Replaces Semaphore, Failed Fast
	 */
	private final Map<Service, AtomicInteger> limit = new HashMap<Service, AtomicInteger>();

	private final List<Invoker> invokers = new ArrayList<Invoker>();

	private final Profile profile;

	public MainInvoker(Profile profile, List<Invoker> invokers) {
		super();
		this.profile = profile;
		this.actived(invokers);
	}

	/**
	 * Load activated Invokers
	 * 
	 * @param invokers
	 */
	private void actived(List<Invoker> invokers) {
		for (Invoker each : invokers) {
			if (each.actived()) {
				this.invokers.add(each);
			}
		}
	}

	@Override
	public boolean actived() {
		return true;
	}

	@Override
	public void subscribe(Service service) throws Exception {
		this.limit.put(service, new AtomicInteger());
	}

	public void unsubscribe(Service service) throws Exception {
		this.limit.remove(service);
	}

	@Override
	public Object invoke(Request request, Method method) throws Throwable {
		// Is flow control enabled?
		return PropertiesUtils.profile(this.profile.profile(request.service()), MainInvoker.THRESHOLD_ENABLED_KEY, MainInvoker.THRESHOLD_ENABLED_DEF) ? this.check(request, method) : this.uncheck(request, method);
	}

	/**
	 * Flow control check
	 * 
	 * @param request
	 * @return
	 * @throws Throwable
	 */
	private Object check(Request request, Method method) throws Throwable {
		try {
			// Threshold exceeded?
			if (this.limit.get(request.service()).incrementAndGet() < PropertiesUtils.profile(this.profile.profile(request.service()), MainInvoker.THRESHOLD_KEY, MainInvoker.THRESHOLD_DEF)) {
				return this.uncheck(request, method);
			}
			// Failed Fast
			throw new KeplerLocalException("ThresholdInvoker have not enough resources (" + this.limit.get(request.service()).get() + ") ... ");
		} finally {
			// Release
			this.limit.get(request.service()).decrementAndGet();
		}
	}

	/**
	 * Standard invocation
	 * 
	 * @param request
	 * @return
	 * @throws Throwable
	 */
	private Object uncheck(Request request, Method method) throws Throwable {
		for (Invoker invoker : this.invokers) {
			Object response = invoker.invoke(request, method);
			if (response != Invoker.EMPTY) {
				return response;
			}
		}
		return null;
	}
}
