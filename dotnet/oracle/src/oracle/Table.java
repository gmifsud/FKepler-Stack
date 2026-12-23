package oracle;

import java.math.BigDecimal;
import java.math.BigInteger;
import java.time.LocalDateTime;
import java.util.Arrays;
import java.util.Collections;
import java.util.Date;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.Callable;

import com.kepler.KeplerTimeoutException;
import com.kepler.generic.reflect.GenericService;
import com.kepler.service.Service;

/**
 * Runs every case of expected.tsv against a provider and prints "CASE name TAB result".
 */
class Table {

	/** Only these messages are part of the contract. Others vary by JDK, or carry timings. */
	private static final List<String> MESSAGES = Arrays.asList("java.lang.IllegalStateException", "java.sql.SQLException", "oracle.OrderException", "com.kepler.KeplerRemoteException");

	static final Service SERVICE = new Service("oracle.OracleService", "1.2.3", "cat");

	private final OracleService service;

	private final GenericService generic;

	Table(OracleService service, GenericService generic) {
		this.service = service;
		this.generic = generic;
	}

	void run() {
		final OracleService s = this.service;
		this.test("text", () -> s.text("hi"));
		this.test("text-empty", () -> s.text(""));
		this.test("text-null", () -> s.text(null));
		this.test("text-emoji", () -> s.text("a\uD83D\uDE00b"));
		// Crosses the 32,768-unit chunk limit with a surrogate pair on the boundary
		this.test("text-long", () -> Table.digest(s.text(Table.longText())));
		this.test("int", () -> s.add(2, -3));
		this.test("int-min", () -> s.add(Integer.MIN_VALUE, 0));
		this.test("long", () -> s.pLong(Long.MIN_VALUE + 1));
		this.test("double", () -> s.pDouble(1.5));
		this.test("double-large", () -> s.pDouble(1e300));
		this.test("double-tenth", () -> s.pDouble(0.1));
		this.test("boolean", () -> s.pBoolean(true));
		this.test("byte", () -> s.pByte((byte) -7));
		this.test("short", () -> s.pShort((short) -300));
		this.test("float", () -> s.pFloat(1.5f));
		this.test("char", () -> s.pChar('c'));
		this.test("byte-boxed", () -> s.bByte((byte) 7));
		this.test("short-boxed", () -> s.bShort((short) 300));
		this.test("float-boxed", () -> s.bFloat(1.5f));
		this.test("float-null", () -> s.bFloat(null));
		this.test("char-boxed", () -> s.bChar('c'));
		this.test("bytes", () -> s.bytes(new byte[] { 0, 1, -1 }));
		this.test("bigdecimal", () -> s.bigDecimal(new BigDecimal("-19.90")));
		this.test("biginteger", () -> s.bigInteger(new BigInteger("-123456789012345678901234567890")));
		this.test("date", () -> s.date(new Date(1766448000123L)));
		this.test("date-negative", () -> s.date(new Date(-1L)));
		this.test("localdatetime", () -> s.localDateTime(LocalDateTime.of(2026, 1, 2, 3, 4, 5)));
		this.test("localdatetime-fraction", () -> s.localDateTime(LocalDateTime.of(2026, 1, 2, 3, 4, 5, 123000000)));
		this.test("localdatetime-old-fraction", () -> s.localDateTime(LocalDateTime.of(1960, 1, 2, 3, 4, 5, 123000000)));
		this.test("enum", () -> s.state(Order.State.PAID));
		this.test("array", () -> s.array(new String[] { "x", null, "y" }));
		this.test("list", () -> s.list(Arrays.asList("x", "y")));
		this.test("set", () -> s.set(new HashSet<String>(Arrays.asList("x"))));
		this.test("map", () -> s.map(Collections.singletonMap("a", 1)));
		this.test("bean", () -> s.order(Order.sample(), Arrays.asList("x", "y")));
		final Order order = Order.sample();
		this.test("shared-reference", () -> s.shared(order, order));
		this.test("overload-string", () -> s.over("x"));
		this.test("overload-integer", () -> s.over(7));
		this.test("void", () -> {
			s.nothing();
			return null;
		});
		this.test("null-result", () -> s.nullResult());
		this.test("undeclared-jdk", () -> s.undeclaredJdk("bad"));
		this.test("undeclared-custom", () -> s.undeclaredCustom("cust"));
		this.test("declared", () -> s.declared("no-stock"));
		this.test("declared-with-cause", () -> s.declaredWithCause("biz"));
		this.test("generic-array", () -> this.generic(new String[] { "java.lang.String", "int" }, "n", 5));
		this.test("generic-map", () -> {
			LinkedHashMap<String, Object> args = new LinkedHashMap<String, Object>();
			args.put("a", "n");
			args.put("b", 6);
			return this.generic(args);
		});
	}

	private Object generic(String[] classes, Object... args) throws Exception {
		try {
			return this.generic.invoke(Table.SERVICE, "generic", classes, args);
		} catch (Exception e) {
			throw e;
		} catch (Throwable e) {
			throw new RuntimeException(e);
		}
	}

	private Object generic(LinkedHashMap<String, Object> args) throws Exception {
		try {
			return this.generic.invoke(Table.SERVICE, "generic", args);
		} catch (Exception e) {
			throw e;
		} catch (Throwable e) {
			throw new RuntimeException(e);
		}
	}

	private void test(String name, Callable<Object> call) {
		String result;
		try {
			result = Table.text(call.call());
		} catch (Throwable e) {
			result = Table.failure(e);
		}
		System.out.println("CASE " + name + "\t" + result);
	}

	private static String longText() {
		StringBuilder text = new StringBuilder();
		for (int index = 0; index < 32767; index++) {
			text.append((char) ('a' + index % 26));
		}
		return text.append("\uD83D\uDE00").append("tail").toString();
	}

	private static String digest(String value) {
		return value.length() + ":" + value.hashCode();
	}

	private static String text(Object value) {
		if (value == null) {
			return "null";
		}
		if ("".equals(value)) {
			return "(empty)";
		}
		if (value instanceof Object[]) {
			return Arrays.toString((Object[]) value);
		}
		if (value instanceof byte[]) {
			return Arrays.toString((byte[]) value);
		}
		if (value instanceof Date) {
			return String.valueOf(((Date) value).getTime());
		}
		StringBuilder ascii = new StringBuilder();
		for (char each : String.valueOf(value).toCharArray()) {
			ascii.append(each < 0x7f && each >= ' ' ? String.valueOf(each) : String.format("\\u%04x", (int) each));
		}
		return ascii.toString();
	}

	private static String failure(Throwable e) {
		String type = e.getClass().getName();
		return "THROW " + type + (!(e instanceof KeplerTimeoutException) && Table.MESSAGES.contains(type) ? ": " + String.valueOf(e.getMessage()).trim() : "");
	}
}
