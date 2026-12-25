package com.kepler.method.impl;

import java.beans.Introspector;
import java.beans.PropertyDescriptor;
import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.core.LocalVariableTableParameterNameDiscoverer;

import com.kepler.advised.AdvisedFinder;
import com.kepler.config.PropertiesUtils;
import com.kepler.method.MethodInfo;
import com.kepler.method.Methods;
import com.kepler.org.apache.commons.lang.reflect.MethodUtils;

/**
 * @author KimShen
 *
 */
public class ActualMethods implements Methods {

	private static final LocalVariableTableParameterNameDiscoverer DISCOVER = new LocalVariableTableParameterNameDiscoverer();

	private static final int MATCHED = PropertiesUtils.get(ActualMethods.class.getName().toLowerCase() + ".matched", 0);

	private static final Set<Class<?>> NOT_MATCHED = new HashSet<Class<?>>();

	private static final Log LOGGER = LogFactory.getLog(ActualMethods.class);

	static {
		ActualMethods.NOT_MATCHED.add(boolean.class);
		ActualMethods.NOT_MATCHED.add(double.class);
		ActualMethods.NOT_MATCHED.add(short.class);
		ActualMethods.NOT_MATCHED.add(float.class);
		ActualMethods.NOT_MATCHED.add(long.class);
		ActualMethods.NOT_MATCHED.add(byte.class);
		ActualMethods.NOT_MATCHED.add(int.class);
	}

	private final MethodComparator comparator = new MethodComparator();

	@Override
	public MethodInfo method(Class<? extends Object> service, String method, Class<?>[] classes) throws Exception {
		Method actual = MethodUtils.getMatchingAccessibleMethod(service, method, classes);
		if (actual == null) {
			throw new NoSuchMethodException("No such method: " + method + " for class: " + service + "[classes=" + Arrays.toString(classes) + "]");
		}
		return new MethodInfo(actual.getParameterTypes(), ActualMethods.DISCOVER.getParameterNames(actual), actual);
	}

	@Override
	public MethodInfo method(Object instance, String method, String[] names) throws Exception {
		List<MethodNames> methods = new ArrayList<MethodNames>();
		Arrays.sort(names, String.CASE_INSENSITIVE_ORDER);
		// Iterate over the service instance's methods (non-Proxy)
		for (Method actual : AdvisedFinder.actual4class(instance).getMethods()) {
			if (actual.getName().equals(method)) {
				methods.add(new MethodNames(MethodUtils.getAccessibleMethod(instance.getClass(), actual.getName(), actual.getParameterTypes()), actual, names));
			}
		}
		for (MethodNames each : methods) {
			// Return the first Method whose parameters match exactly
			if (each.equals()) {
				return each.method();
			}
		}
		// If no exact match, try matching a single-parameter Bean
		if (!methods.isEmpty()) {
			// Sort by match score
			Collections.sort(methods, this.comparator);
			if (methods.get(0).match() > ActualMethods.MATCHED) {
				// Use the wrapped MethodInfo
				return methods.get(0).method(true);
			}
		}
		throw new NoSuchMethodException("No such method: " + method + " for class: " + instance.getClass() + "[names=" + Arrays.toString(names) + "]");
	}

	@Override
	public MethodInfo method(Class<? extends Object> service, String method, int size) throws Exception {
		// Try iterating over the methods
		for (Method actual : service.getMethods()) {
			// Same name and same parameter count means a match
			if (actual.getName().equals(method) && actual.getParameterTypes().length == size) {
				return new MethodInfo(actual.getParameterTypes(), ActualMethods.DISCOVER.getParameterNames(actual), actual);
			}
		}
		throw new NoSuchMethodException("No such method: " + method + " for class: " + service + "[size=" + size + "]");
	}

	private class MethodNames {

		private final String[] names_method;

		private final String[] names_source;

		private final String[] names_sorted;

		private final Method method;

		private Integer match;

		private MethodNames(Method proxy, Method actual, String[] names) {
			super();
			// Get the Method signature and the sorted signature
			this.names_method = ActualMethods.DISCOVER.getParameterNames(actual);
			this.names_sorted = new String[this.names_method.length];
			// Request signature
			this.names_source = names;
			this.method = proxy;
			this.copy();
		}

		private void copy() {
			// Copy names_method -> names_sorted
			System.arraycopy(this.names_method, 0, this.names_sorted, 0, this.names_method.length);
			Arrays.sort(this.names_sorted, String.CASE_INSENSITIVE_ORDER);
		}

		private void count() {
			// Guard case1, more or fewer than 1 parameter is not a valid match
			if (this.method.getParameterTypes().length != 1) {
				this.match = 0;
				return;
			}
			Class<?> param = this.method.getParameterTypes()[0];
			// Guard case2, primitive type
			if (param.isPrimitive()) {
				this.match = 0;
				return;
			}
			// Guard case3, Map is the best match
			if (Map.class.isAssignableFrom(param)) {
				this.match = Integer.MAX_VALUE;
				return;
			}
			try {
				for (PropertyDescriptor descriptor : Introspector.getBeanInfo(param).getPropertyDescriptors()) {
					// Has a setter and the name matches
					if (descriptor.getWriteMethod() != null && Arrays.binarySearch(this.names_source, descriptor.getName()) != -1) {
						this.match = this.match != null ? this.match++ : 1;
					}
				}
				// No match at all: set to 0
				this.match = this.match != null ? this.match : 0;
			} catch (Exception e) {
				ActualMethods.LOGGER.error(e.getMessage(), e);
				this.match = 0;
			}
		}

		public MethodInfo method(boolean wrapper) {
			return new MethodInfo(wrapper, this.method.getParameterTypes(), this.names_method, this.method);
		}

		public MethodInfo method() {
			return this.method(false);
		}

		public boolean equals() {
			return Arrays.equals(this.names_sorted, this.names_source);
		}

		public int match() {
			if (this.match == null) {
				this.count();
			}
			return this.match;
		}
	}

	private class MethodComparator implements Comparator<MethodNames> {

		public int compare(MethodNames m1, MethodNames m2) {
			if (m1.match() == m2.match()) {
				return 0;
			}
			return m1.match() > m2.match() ? -1 : 1;
		}
	}
}
