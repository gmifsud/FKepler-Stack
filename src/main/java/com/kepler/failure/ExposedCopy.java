package com.kepler.failure;

import java.lang.ref.Reference;
import java.lang.reflect.Field;
import java.lang.reflect.Modifier;
import java.util.ArrayDeque;
import java.util.Collections;
import java.util.Deque;
import java.util.IdentityHashMap;
import java.util.Set;

import sun.misc.Unsafe;

/**
 * Copies an exception without its stack trace, cause, suppressed exceptions and every field that leads to another exception. It has to be a copy
 * because the service or a logger can still hold the original, and it has to be made field by field because no public API removes a
 * cause. Uses Unsafe as the Hessian serialisers do, which works on every JDK without --add-opens (ADR 0003).
 */
final class ExposedCopy {

	private static final StackTraceElement[] NO_FRAMES = new StackTraceElement[0];

	/**
	 * How many objects a field may lead to
	 */
	private static final int LIMIT = 10000;

	private static final Unsafe UNSAFE = ExposedCopy.unsafe();

	private static final long SUPPRESSED = ExposedCopy.offset("suppressedExceptions");

	private static final long MESSAGE = ExposedCopy.offset("detailMessage");

	private static final long FRAMES = ExposedCopy.offset("stackTrace");

	private static final long CAUSE = ExposedCopy.offset("cause");

	/**
	 * The JDK's own marker for "nothing suppressed", so that the copy is encoded like any other exception
	 */
	private static final Object NOT_SUPPRESSED = ExposedCopy.UNSAFE.getObject(new Throwable(), ExposedCopy.SUPPRESSED);

	private ExposedCopy() {
	}

	private static Unsafe unsafe() {
		try {
			Field field = Unsafe.class.getDeclaredField("theUnsafe");
			field.setAccessible(true);
			return Unsafe.class.cast(field.get(null));
		} catch (Exception e) {
			throw new IllegalStateException(e);
		}
	}

	private static long offset(String field) {
		try {
			return ExposedCopy.UNSAFE.objectFieldOffset(Throwable.class.getDeclaredField(field));
		} catch (NoSuchFieldException e) {
			throw new IllegalStateException(e);
		}
	}

	/**
	 * Whether the exception was made here. Only a copy refers to this very array, and one that has been received from another node does not.
	 */
	static boolean made(Throwable throwable) {
		return ExposedCopy.UNSAFE.getObject(throwable, ExposedCopy.FRAMES) == ExposedCopy.NO_FRAMES;
	}

	static <T extends Throwable> T of(T throwable) throws InstantiationException {
		Object copy = ExposedCopy.UNSAFE.allocateInstance(throwable.getClass());
		for (Class<?> type = throwable.getClass(); type != Throwable.class; type = type.getSuperclass()) {
			for (Field field : type.getDeclaredFields()) {
				// The compiler adds fields to inner classes, which hold the enclosing service and its variables
				if (!Modifier.isStatic(field.getModifiers()) && !field.isSynthetic()) {
					ExposedCopy.field(throwable, copy, field.getType(), ExposedCopy.UNSAFE.objectFieldOffset(field));
				}
			}
		}
		ExposedCopy.UNSAFE.putObject(copy, ExposedCopy.MESSAGE, ExposedCopy.message(throwable));
		ExposedCopy.UNSAFE.putObject(copy, ExposedCopy.SUPPRESSED, ExposedCopy.NOT_SUPPRESSED);
		ExposedCopy.UNSAFE.putObject(copy, ExposedCopy.FRAMES, ExposedCopy.NO_FRAMES);
		// An exception that is its own cause has none (Throwable.getCause)
		ExposedCopy.UNSAFE.putObject(copy, ExposedCopy.CAUSE, copy);
		@SuppressWarnings("unchecked")
		T exposed = (T) copy;
		return exposed;
	}

	/**
	 * Throwable(Throwable) sets the message to the text of the cause, which is as internal as the cause. Some exceptions of the JDK do the
	 * same with a cause that they keep in a field of their own.
	 */
	private static Object message(Throwable throwable) {
		Object message = ExposedCopy.UNSAFE.getObject(throwable, ExposedCopy.MESSAGE);
		if (message == null || ExposedCopy.quotes(message, throwable, ExposedCopy.UNSAFE.getObject(throwable, ExposedCopy.CAUSE)) || ExposedCopy.quotes(message, throwable, ExposedCopy.cause(throwable))) {
			return null;
		}
		for (Class<?> type = throwable.getClass(); type != Throwable.class; type = type.getSuperclass()) {
			for (Field field : type.getDeclaredFields()) {
				if (!Modifier.isStatic(field.getModifiers()) && !field.getType().isPrimitive() && ExposedCopy.quotes(message, throwable, ExposedCopy.UNSAFE.getObject(throwable, ExposedCopy.UNSAFE.objectFieldOffset(field)))) {
					return null;
				}
			}
		}
		return message;
	}

	private static boolean quotes(Object message, Throwable throwable, Object cause) {
		if (!(cause instanceof Throwable) || cause == throwable) {
			return false;
		}
		try {
			return message.equals(cause.toString());
		} catch (Throwable e) {
			// It may have been readable when it became the message
			return message.toString().startsWith(cause.getClass().getName());
		}
	}

	/**
	 * The cause, or null if it cannot be read: getCause can be overridden
	 */
	static Throwable cause(Throwable throwable) {
		try {
			return throwable.getCause();
		} catch (Throwable e) {
			return null;
		}
	}

	private static void field(Object from, Object to, Class<?> type, long offset) {
		if (type == boolean.class) {
			ExposedCopy.UNSAFE.putBoolean(to, offset, ExposedCopy.UNSAFE.getBoolean(from, offset));
		} else if (type == byte.class) {
			ExposedCopy.UNSAFE.putByte(to, offset, ExposedCopy.UNSAFE.getByte(from, offset));
		} else if (type == short.class) {
			ExposedCopy.UNSAFE.putShort(to, offset, ExposedCopy.UNSAFE.getShort(from, offset));
		} else if (type == char.class) {
			ExposedCopy.UNSAFE.putChar(to, offset, ExposedCopy.UNSAFE.getChar(from, offset));
		} else if (type == int.class) {
			ExposedCopy.UNSAFE.putInt(to, offset, ExposedCopy.UNSAFE.getInt(from, offset));
		} else if (type == float.class) {
			ExposedCopy.UNSAFE.putFloat(to, offset, ExposedCopy.UNSAFE.getFloat(from, offset));
		} else if (type == long.class) {
			ExposedCopy.UNSAFE.putLong(to, offset, ExposedCopy.UNSAFE.getLong(from, offset));
		} else if (type == double.class) {
			ExposedCopy.UNSAFE.putDouble(to, offset, ExposedCopy.UNSAFE.getDouble(from, offset));
		} else {
			Object value = ExposedCopy.UNSAFE.getObject(from, offset);
			ExposedCopy.UNSAFE.putObject(to, offset, ExposedCopy.internal(value) ? null : value);
		}
	}

	/**
	 * Whether a value is, or leads to, an exception or a stack frame. Reads fields and never calls the value's own code, which could throw
	 * or have side effects. Also true for a value that leads to too many others to tell.
	 */
	static boolean internal(Object value) {
		Set<Object> visited = Collections.newSetFromMap(new IdentityHashMap<Object, Boolean>());
		Deque<Object> pending = new ArrayDeque<Object>();
		ExposedCopy.add(value, visited, pending);
		while (!pending.isEmpty()) {
			Object each = pending.pop();
			if (each instanceof Throwable || each instanceof StackTraceElement || visited.size() > ExposedCopy.LIMIT) {
				return true;
			}
			if (each instanceof Object[]) {
				for (Object element : (Object[]) each) {
					ExposedCopy.add(element, visited, pending);
				}
			} else {
				try {
					ExposedCopy.fields(each, visited, pending);
				} catch (Exception | LinkageError e) {
					// A field that cannot be read, or a class that is not there. It could be an exception
					return true;
				}
			}
		}
		return false;
	}

	private static void add(Object value, Set<Object> visited, Deque<Object> pending) {
		if (value != null && !(value instanceof String) && !(value instanceof Number && value.getClass().getName().startsWith("java.lang.")) && !(value instanceof Enum) && !(value instanceof Class) && visited.add(value)) {
			pending.push(value);
		}
	}

	private static void fields(Object value, Set<Object> visited, Deque<Object> pending) throws Exception {
		for (Class<?> type = value.getClass(); type != null && !type.isArray(); type = type.getSuperclass()) {
			if (type == Reference.class) {
				// The collector owns the field
				ExposedCopy.add(Reference.class.cast(value).get(), visited, pending);
				break;
			}
			for (Field field : type.getDeclaredFields()) {
				if (!Modifier.isStatic(field.getModifiers()) && !field.getType().isPrimitive()) {
					ExposedCopy.add(ExposedCopy.read(value, field), visited, pending);
				}
			}
		}
	}

	private static Object read(Object value, Field field) throws Exception {
		try {
			return ExposedCopy.UNSAFE.getObject(value, ExposedCopy.UNSAFE.objectFieldOffset(field));
		} catch (UnsupportedOperationException e) {
			// Records and hidden classes
			field.setAccessible(true);
			return field.get(value);
		}
	}
}
