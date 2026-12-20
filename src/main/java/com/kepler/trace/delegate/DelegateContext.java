package com.kepler.trace.delegate;

import org.aspectj.lang.ProceedingJoinPoint;

import com.kepler.header.impl.TraceContext;
import com.kepler.id.impl.GuidGenerator;

/**
 * @author KimShen
 *
 */
public class DelegateContext {

	private final GuidGenerator generator;

	public DelegateContext(GuidGenerator generator) {
		super();
		this.generator = generator;
	}

	/**
	 * Attach the Trace to the context thread
	 * 
	 * @param point
	 * @return
	 * @throws Throwable
	 */
	public Object process(ProceedingJoinPoint point) throws Throwable {
		try {
			// Load the Trace
			TraceContext.getTraceOnCreate(this.generator.toString(this.generator.generate()));
			return point.proceed(point.getArgs());
		} finally {
			// Release the Trace
			TraceContext.release();
		}
	}
}
