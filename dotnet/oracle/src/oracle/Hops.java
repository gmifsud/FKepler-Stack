package oracle;

import com.kepler.annotation.Autowired;
import com.kepler.header.Headers;
import com.kepler.header.HeadersContext;
import com.kepler.trace.Trace;

/**
 * The Java nodes of a chain.
 */
public class Hops {

	private static final String TRACE_PARENT = "traceparent";

	static String seen(HeadersContext context) {
		Headers headers = context.get();
		return String.format("java %s=%s %s=%s;", Trace.TRACE, headers.get(Trace.TRACE), Hops.TRACE_PARENT, headers.get(Hops.TRACE_PARENT));
	}

	@Autowired(version = "1")
	public static class First implements Hop {

		private final HeadersContext context;

		private final Hop next;

		public First(HeadersContext context, Hop next) {
			this.context = context;
			this.next = next;
		}

		public String pass(String seen) {
			return this.next.pass(seen + Hops.seen(this.context));
		}
	}

	@Autowired(version = "2")
	public static class Last implements Hop {

		private final HeadersContext context;

		public Last(HeadersContext context) {
			this.context = context;
		}

		public String pass(String seen) {
			return seen + Hops.seen(this.context);
		}
	}
}
