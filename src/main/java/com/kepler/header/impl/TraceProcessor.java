package com.kepler.header.impl;

import com.kepler.config.Profile;
import com.kepler.config.PropertiesUtils;
import com.kepler.header.Headers;
import com.kepler.header.HeadersProcessor;
import com.kepler.id.impl.GuidGenerator;
import com.kepler.org.apache.commons.lang.StringUtils;
import com.kepler.service.Service;
import com.kepler.trace.Trace;

/**
 * Stores the current thread's Trace ID in the Header
 * 
 * @author zhangjiehao 2016-01-06
 */
public class TraceProcessor implements HeadersProcessor {

	private static final int SORT = PropertiesUtils.get(TraceProcessor.class.getName().toLowerCase() + ".sort", Integer.MAX_VALUE);

	private final GuidGenerator generator;

	private final Profile profile;

	public TraceProcessor(Profile profile, GuidGenerator idGenerator) {
		super();
		this.profile = profile;
		this.generator = idGenerator;
	}

	@Override
	public Headers process(Service service, Headers headers) {
		// Generate if Trace is enabled
		if (PropertiesUtils.profile(this.profile.profile(service), Trace.ENABLED_KEY, Trace.ENABLED_DEF) && headers != null) {
			this.process4trace(headers);
			this.process4span(headers);
		} else {
			if (headers != null) {
				this.reset(headers);
			}
		}
		return headers;
	}

	private void process4span(Headers headers) {
		// Create the SPAN ID
		headers.put(Trace.SPAN, this.generator.toString(this.generator.generate()));
		// Record the Trace start time
		headers.put(Trace.START_TIME, String.valueOf(System.currentTimeMillis()));
	}

	private void process4trace(Headers headers) {
		// Use the existing Trace ID if present, otherwise create a new Trace ID
		if (!StringUtils.isEmpty(headers.get(Trace.TRACE_COVER))) {
			headers.putIfAbsent(Trace.TRACE, headers.get(Trace.TRACE_COVER));
		} else {
			headers.putIfAbsent(Trace.TRACE, this.generator.toString(this.generator.generate()));
		}
	}

	private void reset(Headers headers) {
		headers.delete(Trace.TRACE);
		headers.delete(Trace.TRACE_COVER);
		headers.delete(Trace.SPAN);
		headers.delete(Trace.SPAN_PARENT);
		headers.delete(Trace.START_TIME);
	}

	@Override
	public int sort() {
		return TraceProcessor.SORT;
	}
}
