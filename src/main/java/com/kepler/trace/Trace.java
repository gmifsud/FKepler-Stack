package com.kepler.trace;

import com.kepler.config.PropertiesUtils;
import com.kepler.protocol.Request;
import com.kepler.protocol.Response;

/**
 * Request tracing
 * 
 * @author zhangjiehao
 */
public interface Trace {

	public static final String ENABLED_KEY = Trace.class.getName().toLowerCase() + ".enabled";

	public static final boolean ENABLED_DEF = PropertiesUtils.get(Trace.ENABLED_KEY, false);

	public static final String TRACE = "trace";

	public static final String TRACE_SPAN_PARENT = "p_span";

	public static final String TRACE_SPAN_CHILD = "c_span";

	public static final String TRACE_COVER = "trace_to_cover";

	public static final String SPAN = "span";

	public static final String SPAN_PARENT = "parent_span";

	public static final String START_TIME = "start_time";

	/**
	 * @param request request
	 * @param response response
	 * @param local local host
	 * @param remote remote host
	 * @param waiting request wait time
	 * @param elapse request elapsed time
	 * @param received request receipt time
	 */
	public void trace(Request request, Response response, String local, String remote, long waiting, long elapse, long received);
}
