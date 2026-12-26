package oracle;

import java.util.Arrays;
import java.util.Date;
import java.util.HashSet;
import java.util.LinkedHashMap;

import com.kepler.KeplerGenericException;
import com.kepler.generic.reflect.GenericService;

/**
 * Runs every case of generic.tsv against a provider that accepts generic calls to all its operations, and prints "CASE name TAB result".
 */
class Generics {

	private static final String[] TEXT_INT = { "java.lang.String", "int" };

	private static final String[] ORDER = { "oracle.Order", "java.util.List" };

	private final GenericService generic;

	Generics(GenericService generic) {
		this.generic = generic;
	}

	void run() {
		this.typed("int-from-text", "generic", TEXT_INT, "n", "7");
		this.typed("int-from-long", "generic", TEXT_INT, "n", 7L);
		this.typed("int-from-fraction", "generic", TEXT_INT, "n", 2.7);
		this.typed("int-from-bad-text", "generic", TEXT_INT, "n", "x");
		this.typed("int-from-null", "generic", TEXT_INT, "n", null);
		this.typed("byte-too-large", "pByte", new String[] { "byte" }, 300);
		this.typed("double-from-int", "pDouble", new String[] { "double" }, 7);
		this.typed("float-from-double", "pFloat", new String[] { "float" }, 1.5);
		this.typed("boolean-from-text", "pBoolean", new String[] { "boolean" }, "TRUE");
		this.typed("boolean-from-other-text", "pBoolean", new String[] { "boolean" }, "yes");
		this.typed("char", "pChar", new String[] { "char" }, "c");
		this.typed("text-from-int", "generic", TEXT_INT, 1, 5);
		this.typed("text-from-double", "generic", TEXT_INT, 1e300, 5);
		this.typed("text-from-list", "generic", TEXT_INT, Arrays.asList("p", "q"), 5);
		this.typed("bigdecimal-from-text", "bigDecimal", new String[] { "java.math.BigDecimal" }, "1.50");
		this.typed("bigdecimal-from-double", "bigDecimal", new String[] { "java.math.BigDecimal" }, 0.1);
		this.typed("biginteger-from-int", "bigInteger", new String[] { "java.math.BigInteger" }, 5);
		this.typed("date", "date", new String[] { "java.util.Date" }, new Date(5));
		this.typed("date-from-long", "date", new String[] { "java.util.Date" }, 5L);
		this.typed("date-from-digits", "date", new String[] { "java.util.Date" }, "5");
		this.typed("date-from-text", "date", new String[] { "java.util.Date" }, "2026-01-02 03:04:05");
		this.typed("date-from-iso", "date", new String[] { "java.util.Date" }, "2026-01-02T03:04:05Z");
		this.typed("localdatetime-from-text", "localDateTime", new String[] { "java.time.LocalDateTime" }, "2026-01-02 03:04:05");
		this.typed("enum-from-text", "state", new String[] { "oracle.Order$State" }, "PAID");
		this.typed("enum-from-bad-text", "state", new String[] { "oracle.Order$State" }, "NOPE");
		this.typed("bytes", "bytes", new String[] { "[B" }, new byte[] { 0, 1, -1 });
		this.typed("bytes-from-list", "bytes", new String[] { "[B" }, Arrays.asList(1, (byte) -1, "2"));
		this.typed("list-of-ints", "list", new String[] { "java.util.List" }, Arrays.asList(1, 2));
		this.typed("list-from-array", "list", new String[] { "java.util.List" }, new Object[] { new String[] { "x" } });
		this.typed("list-from-text", "list", new String[] { "java.util.List" }, "x");
		this.typed("list-from-null", "list", new String[] { "java.util.List" }, new Object[] { null });
		this.typed("array-from-list", "array", new String[] { "[Ljava.lang.String;" }, Arrays.asList("x", "y"));
		this.typed("set", "set", new String[] { "java.util.Set" }, new HashSet<String>(Arrays.asList("x")));
		this.typed("map", "map", new String[] { "java.util.Map" }, Generics.map("a", "1"));
		this.typed("bean-from-map", "order", ORDER, Generics.map("id", "42", "total", "19.90", "state", "PAID", "when", 5L, "lines", Arrays.asList(1), "qty", Generics.map("a", "2"), "unknown", 1), Arrays.asList("t"));
		this.typed("bean", "order", ORDER, Order.sample(), Arrays.asList("t"));
		this.typed("bean-from-text", "order", ORDER, "x", Arrays.asList("t"));
		this.typed("bean-result", "genericSample", new String[] {});

		this.typed("no-types", "generic", null, "n", 5);
		this.typed("no-types-overloaded", "over", null, 7);
		this.typed("too-few", "generic", TEXT_INT, "n");
		this.typed("too-many", "generic", TEXT_INT, "n", 5, 6);
		this.typed("wrong-type", "generic", new String[] { "java.lang.String", "long" }, "n", 5L);
		this.typed("wrong-type-overloaded", "over", new String[] { "long" }, 7L);
		this.typed("unknown-class", "generic", new String[] { "no.Such", "int" }, "n", 5);
		this.typed("unknown-operation", "nope", TEXT_INT, "n", 5);
		this.typed("void", "nothing", new String[] {});
		this.typed("void-null-arguments", "nothing", null, (Object[]) null);

		this.named("named-in-any-order", "generic", "b", 6, "a", "n");
		this.named("named-missing", "generic", "a", "n");
		this.named("named-extra", "generic", "a", "n", "b", 6, "c", 1);
		this.named("named-in-other-case", "generic", "A", "n", "B", 6);
		this.named("named-overloaded", "over", "value", "x");
		this.named("named-entries", "map", "a", 1, "b", 2);
		this.named("named-void", "nothing");

		this.typed("declared", "declared", new String[] { "java.lang.String" }, "no-stock");
		this.typed("undeclared", "undeclaredCustom", new String[] { "java.lang.String" }, "cust");
	}

	private interface Call {
		Object run() throws Throwable;
	}

	private void typed(String name, String operation, String[] types, Object... args) {
		this.test(name, () -> this.generic.invoke(Table.SERVICE, operation, types, args));
	}

	private void named(String name, String operation, Object... entries) {
		this.test(name, () -> this.generic.invoke(Table.SERVICE, operation, Generics.map(entries)));
	}

	private void test(String name, Call call) {
		String result;
		try {
			result = Table.text(call.run());
		} catch (KeplerGenericException e) {
			result = "THROW " + e.getClass().getName() + ": " + String.valueOf(e.getMessage()).trim() + (e.getThrowableClass() == null ? "" : " " + e.getThrowableClass().get(0) + Table.text(e.getFields()));
		} catch (Throwable e) {
			result = Table.failure(e);
		}
		System.out.println("CASE " + name + "\t" + result);
	}

	private static LinkedHashMap<String, Object> map(Object... entries) {
		LinkedHashMap<String, Object> map = new LinkedHashMap<String, Object>();
		for (int index = 0; index < entries.length; index += 2) {
			map.put((String) entries[index], entries[index + 1]);
		}
		return map;
	}
}
