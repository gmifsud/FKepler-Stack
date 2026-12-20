package com.kepler.header.impl;

import java.util.UUID;

import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;
import org.springframework.util.StringUtils;

import com.kepler.config.PropertiesUtils;
import com.kepler.header.Headers;
import com.kepler.org.apache.commons.lang.reflect.MethodUtils;
import com.kepler.trace.Trace;

/**
 * Trace context
 * 
 * @author KimShen
 *
 */
public class TraceContext {

	/**
	 * Whether Log4j.MDC is enabled
	 */
	private static final boolean MDC = PropertiesUtils.get(TraceContext.class.getName().toLowerCase() + ".log4j_mdc", false);

	private static final Log LOGGER = LogFactory.getLog(TraceContext.class);

	/**
	 * Log4j.MDC
	 */
	private static Class<?> CLASS;

	static {
		// Load Log4j.MDC
		if (TraceContext.MDC) {
			try {
				TraceContext.CLASS = Class.forName("org.apache.log4j.MDC");
			} catch (Exception e) {
				TraceContext.LOGGER.warn(e.getMessage(), e);
			}
		}
	}

	/**
	 * Create a Trace
	 * 
	 * @param headers current context
	 * @return the created Trace
	 */
	private static String trace(String trace) {
		Headers headers = TraceContext.getHeaders();
		headers.put(Trace.TRACE, trace);
		headers.put(Trace.TRACE + "_orig", trace);
		headers.put(Trace.TRACE_COVER, trace);
		headers.put(Trace.TRACE_COVER + "_orig", trace);
		try {
			if (TraceContext.CLASS != null) {
				MethodUtils.invokeStaticMethod(TraceContext.CLASS, "put", new Object[] { Trace.TRACE, trace });
			}
		} catch (Exception e) {
			TraceContext.LOGGER.error(e.getMessage(), e);
		}
		return trace;
	}

	/**
	 * Try to get the Headers from the context
	 * 
	 * @return
	 */
	private static Headers getHeaders() {
		// When acting as a service and the upstream system has Headers disabled, Headers may be null
		Headers headers = ThreadHeaders.HEADERS.get();
		if (headers == null) {
			ThreadHeaders.HEADERS.set(headers = new LazyHeaders());
		}
		return headers;
	}

	public static String getSpan() {
		return TraceContext.getHeaders().get(Trace.SPAN + "_orig");
	}

	public static String getParent() {
		return TraceContext.getHeaders().get(Trace.SPAN_PARENT + "_orig");
	}

	public static String getTrace() {
		Headers headers = TraceContext.getHeaders();
		String curr = headers.get(Trace.TRACE);
		String orig = headers.get(Trace.TRACE + "_orig");
		String cover_curr = headers.get(Trace.TRACE_COVER);
		String cover_orig = headers.get(Trace.TRACE_COVER + "_orig");
		// Guard case1
		if (!StringUtils.isEmpty(orig)) {
			return orig;
		}
		// Guard case2
		if (!StringUtils.isEmpty(curr)) {
			return curr;
		}
		// Guard case3
		if (!StringUtils.isEmpty(cover_orig)) {
			return cover_orig;
		}
		// Guard case4
		if (!StringUtils.isEmpty(cover_curr)) {
			return cover_curr;
		}
		return null;
	}

	public static String getTraceOnCreate() {
		return TraceContext.getTraceOnCreate(null);
	}

	public static String getTraceOnCreate(String trace) {
		String trace_selected = TraceContext.getTrace();
		// Return the Trace if one already exists
		if (!StringUtils.isEmpty(trace_selected)) {
			return trace_selected;
		}
		// Otherwise use the given Trace or a UUID
		return TraceContext.trace(!StringUtils.isEmpty(trace) ? trace : UUID.randomUUID().toString());
	}

	/**
	 * Release the Trace in the context (subsequent calls will break the trace chain)
	 * 
	 * @return
	 */
	public static void release() {
		// Headers passed from the server side may be null if disabled
		Headers headers = ThreadHeaders.HEADERS.get();
		if (headers != null) {
			headers.delete(Trace.SPAN);
			headers.delete(Trace.SPAN + "_orig");
			headers.delete(Trace.SPAN_PARENT);
			headers.delete(Trace.SPAN_PARENT + "_orig");
			headers.delete(Trace.TRACE);
			headers.delete(Trace.TRACE + "_orig");
			headers.delete(Trace.TRACE_COVER);
			headers.delete(Trace.TRACE_COVER + "_orig");
			headers.delete(Trace.TRACE_SPAN_CHILD);
			headers.delete(Trace.TRACE_SPAN_CHILD + "_orig");
			headers.delete(Trace.TRACE_SPAN_PARENT);
			headers.delete(Trace.TRACE_SPAN_PARENT + "_orig");
		}
	}
}
