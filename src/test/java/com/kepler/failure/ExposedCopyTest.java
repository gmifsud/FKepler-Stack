package com.kepler.failure;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotSame;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.File;
import java.math.BigDecimal;
import java.sql.SQLException;
import java.time.ZonedDateTime;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Calendar;
import java.util.Collections;
import java.util.Date;
import java.util.List;
import java.util.Locale;
import java.util.UUID;
import java.util.concurrent.atomic.AtomicReference;

import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;

class ExposedCopyTest {

	private static class Base extends Exception {

		private static final long serialVersionUID = 1L;

		private final int hidden = 11;

		private Base(Throwable cause) {
			super("message", cause);
		}
	}

	private static final class Everything extends Base {

		private static final long serialVersionUID = 1L;

		private final int hidden = 12;

		private boolean a = true;

		private byte b = 1;

		private short c = 2;

		private char d = 'd';

		private int e = 3;

		private float f = 4.5f;

		private long g = Long.MIN_VALUE;

		private double h = 5.5;

		private String text = "text";

		private int[] numbers = new int[] { 1 };

		private List<String> texts = Arrays.asList("one", null);

		private Object[] frames = new Object[] { "one", new Object[] { new StackTraceElement("a", "b", "c", 1) } };

		private Object map = Collections.singletonMap("key", Collections.singletonList(new Exception()));

		private Object keys = Collections.singletonMap(new Exception(), "value");

		private Everything(Throwable cause) {
			super(cause);
		}
	}

	@Test
	@DisplayName("SRV-014: a copy has every field of every type and class level, except those that hold exceptions or stack frames")
	void copiesFields() throws Exception {
		Everything original = new Everything(new Exception("cause"));
		original.addSuppressed(new Exception("suppressed"));
		assertFalse(ExposedCopy.made(original));

		Everything copy = (Everything) ExposedCopy.of(original);
		assertNotSame(original, copy);
		assertTrue(ExposedCopy.made(copy));
		assertEquals("message", copy.getMessage());
		assertEquals(original.toString(), copy.toString());
		// Read reflectively: javac inlines constant fields
		for (Class<?> type : new Class<?>[] { Base.class, Everything.class }) {
			java.lang.reflect.Field hidden = type.getDeclaredField("hidden");
			hidden.setAccessible(true);
			assertEquals(hidden.get(original), hidden.get(copy));
		}
		assertEquals(Arrays.<Object>asList(true, (byte) 1, (short) 2, 'd', 3, 4.5f, Long.MIN_VALUE, 5.5), Arrays.<Object>asList(copy.a, copy.b, copy.c, copy.d, copy.e, copy.f, copy.g, copy.h));
		assertSame(original.text, copy.text);
		assertSame(original.numbers, copy.numbers);
		assertSame(original.texts, copy.texts);
		assertNull(copy.frames);
		assertNull(copy.map);
		assertNull(copy.keys);
		// Still usable as an exception
		copy.addSuppressed(new Exception());
		assertEquals(1, copy.getSuppressed().length);
		assertEquals(1, original.getSuppressed().length);
	}

	@Test
	@DisplayName("SRV-019: the search for exceptions in a field ends in a cycle, and gives up on a field that leads to too many objects")
	void searchEnds() {
		List<Object> cycle = new ArrayList<Object>();
		cycle.add(cycle);
		assertFalse(ExposedCopy.internal(cycle));
		cycle.add(new AtomicReference<Object>(new Object[] { new Exception() }));
		assertTrue(ExposedCopy.internal(cycle));

		List<Object> large = new ArrayList<Object>();
		for (int index = 0; index < 9000; index++) {
			large.add(new Object());
		}
		assertFalse(ExposedCopy.internal(large));
		large.addAll(Arrays.asList(new Object[2000][1]));
		assertTrue(ExposedCopy.internal(large));
		// What exceptions usually hold
		assertFalse(ExposedCopy.internal(Arrays.<Object>asList(new Date(), Locale.UK, Calendar.getInstance(), new BigDecimal("1.5"), UUID.randomUUID(), ZonedDateTime.now(), Collections.singletonMap("key", Thread.State.NEW), new File("a"), Object.class)));
	}

	@Test
	@DisplayName("SRV-015: a copy of a JDK exception keeps its details and loses the chain it holds")
	void copiesJdkException() throws Exception {
		SQLException original = new SQLException("text", "42000", 7);
		original.setNextException(new SQLException("next"));
		SQLException copy = (SQLException) ExposedCopy.of(original);
		assertEquals("text", copy.getMessage());
		assertEquals("42000", copy.getSQLState());
		assertEquals(7, copy.getErrorCode());
		assertNull(copy.getNextException());
		assertEquals("next", original.getNextException().getMessage());
	}
}
