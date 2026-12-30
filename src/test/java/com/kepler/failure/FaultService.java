package com.kepler.failure;

import com.kepler.KeplerException;
import com.kepler.KeplerRemoteException;
import com.kepler.annotation.Generic;
import com.kepler.annotation.QuietMethod;
import com.kepler.annotation.QuietThrowable;

/**
 * Service whose methods fail in every way a provider can. SECRET stands for whatever must stay on the provider.
 */
public interface FaultService {

	public static final String SECRET = "db-internal:1521";

	@Generic
	public String declared(String variant) throws OrderException, CodedException, NumberedException, javax.xml.transform.TransformerException, KeplerRemoteException, java.util.concurrent.ExecutionException;

	@Generic
	public String broad(String variant) throws Exception;

	@QuietMethod(quiet = IllegalStateException.class)
	public String quiet(String variant);

	@Generic
	public String undeclared(String variant);

	public Object unencodable(String variant);

	@Generic
	public String echo(String arg);

	public static class OrderException extends Exception {

		private static final long serialVersionUID = 1L;

		public String sku;

		public Throwable origin;

		public Object history;

		public Object details;

		public Object reference;

		/**
		 * For Jackson
		 */
		public OrderException() {
			super();
		}

		public OrderException(String message) {
			super(message);
		}

		public OrderException(Throwable cause) {
			super(cause);
		}

		public OrderException(String message, Throwable cause) {
			super(message, cause);
		}
	}

	@QuietThrowable
	public static class OutcomeException extends RuntimeException {

		private static final long serialVersionUID = 1L;

		public OutcomeException() {
			super();
		}

		public OutcomeException(String message) {
			super(message);
		}
	}

	public static class InternalException extends RuntimeException {

		private static final long serialVersionUID = 1L;

		public InternalException(String message, Throwable cause) {
			super(message, cause);
		}
	}

	/**
	 * Neither Serializable (Hessian) nor readable (Jackson)
	 */
	public static class Unencodable {

		public String getValue() {
			throw new IllegalStateException(FaultService.SECRET);
		}
	}

	public static class Impl implements FaultService, java.io.Serializable {

		private static final long serialVersionUID = 1L;

		private final String password = String.valueOf(FaultService.SECRET);

		/**
		 * The last exception thrown, as the service still holds it
		 */
		public volatile Throwable thrown;

		private <T extends Throwable> T keep(T throwable) {
			this.thrown = throwable;
			return throwable;
		}

		private static Throwable secret() {
			return new java.sql.SQLException(FaultService.SECRET);
		}

		@Override
		public String declared(String variant) throws OrderException, CodedException, NumberedException, javax.xml.transform.TransformerException, KeplerRemoteException, java.util.concurrent.ExecutionException {
			switch (variant) {
			case "plain":
				throw this.keep(new OrderException("no-stock"));
			case "coded":
				throw this.keep(new CodedException("no-stock", "OUT_OF_STOCK"));
			case "numbered":
				throw this.keep(new NumberedException("no-stock", 42));
			case "self-caused":
				throw this.keep(new SelfCaused("no-stock"));
			case "message-from-cause":
				throw this.keep(new OrderException(Impl.secret()));
			case "message-from-other-cause":
				throw this.keep(new OrderException(new IllegalStateException("other")));
			case "wrapped":
				throw this.keep(new InternalException(FaultService.SECRET, new OrderException("no-stock", Impl.secret())));
			case "proxied":
				throw this.keep(new java.lang.reflect.UndeclaredThrowableException(new OrderException("no-stock", Impl.secret())));
			case "own-cause":
				throw this.keep(new javax.xml.transform.TransformerException(Impl.secret()));
			case "anonymous":
				// Otherwise the service is dropped because it holds an exception
				this.thrown = null;
				throw new OrderException("no-stock") {
					private static final long serialVersionUID = 1L;
				};
			case "relayed":
				throw this.keep(new KeplerRemoteException("no-stock").code("UNAVAILABLE"));
			case "execution":
				throw this.keep(new java.util.concurrent.ExecutionException("no-stock", Impl.secret()));
			case "unreadable-cause":
				throw this.keep(new OrderException("no-stock", new Unreadable()));
			case "failing-cause":
				throw this.keep(new OrderException("no-stock", new Failing()));
			case "closed-cause":
				Closing cause = new Closing();
				OrderException closed = new OrderException(cause);
				cause.closed = true;
				throw this.keep(closed);
			case "unreadable-field":
				OrderException unreadable = new OrderException("no-stock");
				unreadable.sku = "sku-7";
				unreadable.reference = new UnreadableReference();
				throw this.keep(unreadable);
			default:
				OrderException exception = new OrderException("no-stock", Impl.secret());
				exception.addSuppressed(new InternalException(FaultService.SECRET, null));
				exception.sku = "sku-7";
				exception.origin = Impl.secret();
				exception.details = new java.util.ArrayList<Object>(java.util.Arrays.asList(new Detail(Impl.secret())));
				exception.reference = new java.util.concurrent.atomic.AtomicReference<Object>(Impl.secret());
				exception.history = new java.util.ArrayList<Object>(java.util.Arrays.asList("attempt", Impl.secret()));
				throw this.keep(exception);
			}
		}

		@Override
		public String broad(String variant) throws Exception {
			throw this.keep(new OrderException(FaultService.SECRET));
		}

		@Override
		public String quiet(String variant) {
			throw this.keep(variant.equals("annotated") ? new OutcomeException("expected") : new IllegalStateException("expected"));
		}

		@Override
		public String undeclared(String variant) {
			switch (variant) {
			case "error":
				throw this.keep(new AssertionError(FaultService.SECRET));
			case "custom":
				throw this.keep(new InternalException(FaultService.SECRET, Impl.secret()));
			case "unreadable":
				throw this.keep(new Unreadable());
			case "cycle":
				throw this.keep(new InternalException(FaultService.SECRET, new Cyclic()));
			default:
				throw this.keep(new IllegalStateException(FaultService.SECRET));
			}
		}

		@Override
		public Object unencodable(String variant) {
			return new Unencodable();
		}

		@Override
		public String echo(String arg) {
			return arg;
		}
	}

	/**
	 * Part of an exception, and holds another one
	 */
	public static class Detail implements java.io.Serializable {

		private static final long serialVersionUID = 1L;

		public Throwable origin;

		public Detail(Throwable origin) {
			this.origin = origin;
		}
	}

	/**
	 * Has a field with the name of the one that carries Kepler's codes
	 */
	public static class CodedException extends KeplerException {

		private static final long serialVersionUID = 1L;

		public final String code;

		public CodedException(String message, String code) {
			super(message);
			this.code = code;
		}
	}

	public static class NumberedException extends KeplerException {

		private static final long serialVersionUID = 1L;

		public final int code;

		public NumberedException(String message, int code) {
			super(message);
			this.code = code;
		}
	}

	public static class SelfCaused extends OrderException {

		private static final long serialVersionUID = 1L;

		public SelfCaused(String message) {
			super(message);
		}

		@Override
		public synchronized Throwable getCause() {
			return this;
		}
	}

	/**
	 * Its text can no longer be read once something is closed
	 */
	public static class Closing extends RuntimeException {

		private static final long serialVersionUID = 1L;

		private boolean closed;

		@Override
		public String getMessage() {
			if (this.closed) {
				throw new IllegalStateException("closed");
			}
			return FaultService.SECRET;
		}
	}

	public static class Failing extends RuntimeException {

		private static final long serialVersionUID = 1L;

		@Override
		public String getMessage() {
			throw new StackOverflowError();
		}
	}

	/**
	 * A wrapper of which nothing can be read
	 */
	public static class UnreadableWrapper extends java.util.concurrent.ExecutionException {

		private static final long serialVersionUID = 1L;

		@Override
		public String getMessage() {
			throw new IllegalStateException(FaultService.SECRET);
		}

		@Override
		public synchronized Throwable getCause() {
			throw new IllegalStateException(FaultService.SECRET);
		}
	}

	/**
	 * As the JDK's own cleaners do
	 */
	public static class UnreadableReference extends java.lang.ref.WeakReference<Object> {

		public UnreadableReference() {
			super(new Object());
		}

		@Override
		public Object get() {
			throw new UnsupportedOperationException();
		}
	}

	/**
	 * An exception that cannot even be logged
	 */
	public static class Unreadable extends RuntimeException {

		private static final long serialVersionUID = 1L;

		@Override
		public String getMessage() {
			throw new IllegalStateException(FaultService.SECRET);
		}
	}

	/**
	 * An exception that reports itself as its own cause, as some libraries do
	 */
	public static class Cyclic extends RuntimeException {

		private static final long serialVersionUID = 1L;

		public Cyclic() {
			super(FaultService.SECRET);
		}

		@Override
		public synchronized Throwable getCause() {
			return this;
		}
	}
}
