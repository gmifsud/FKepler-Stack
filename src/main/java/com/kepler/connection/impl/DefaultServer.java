package com.kepler.connection.impl;

import java.util.concurrent.ThreadPoolExecutor;

import com.kepler.invoker.Invoker;
import org.apache.commons.logging.Log;
import org.apache.commons.logging.LogFactory;

import com.kepler.KeplerException;
import com.kepler.KeplerTimeoutException;
import com.kepler.ack.impl.AckFuture;
import com.kepler.config.PropertiesUtils;
import com.kepler.connection.Reject;
import com.kepler.connection.codec.CodecHeader;
import com.kepler.connection.codec.Decoder;
import com.kepler.connection.codec.Encoder;
import com.kepler.failure.RemoteFailures;
import com.kepler.header.HeadersContext;
import com.kepler.host.impl.ServerHost;
import com.kepler.org.apache.commons.lang.StringUtils;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestProcessor;
import com.kepler.protocol.Response;
import com.kepler.protocol.ResponseFactories;
import com.kepler.quality.Quality;
import com.kepler.queue.QueueExecutor;
import com.kepler.queue.QueueRunnable;
import com.kepler.service.ExportedContext;
import com.kepler.token.TokenContext;
import com.kepler.trace.Trace;

import io.netty.bootstrap.ServerBootstrap;
import io.netty.buffer.ByteBuf;
import io.netty.buffer.PooledByteBufAllocator;
import io.netty.channel.ChannelHandler.Sharable;
import io.netty.channel.ChannelHandlerContext;
import io.netty.channel.ChannelInboundHandlerAdapter;
import io.netty.channel.ChannelInitializer;
import io.netty.channel.ChannelOption;
import io.netty.channel.nio.NioEventLoopGroup;
import io.netty.channel.socket.SocketChannel;
import io.netty.handler.codec.LengthFieldBasedFrameDecoder;
import io.netty.handler.codec.LengthFieldPrepender;
import io.netty.handler.timeout.IdleStateEvent;
import io.netty.handler.timeout.IdleStateHandler;

/**
 * @author kim 2015-07-08
 */
public class DefaultServer {

	private static final int EVENTLOOP_PARENT = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".eventloop_parent", Math.max(Runtime.getRuntime().availableProcessors() / 2, 2));

	private static final int EVENTLOOP_CHILD = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".eventloop_child", Runtime.getRuntime().availableProcessors() * 2);

	private static final int BUFFER_SEND = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".buffer_send", Integer.MAX_VALUE);

	private static final int BUFFER_RECV = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".buffer_recv", Integer.MAX_VALUE);

	private static final boolean IDLE_CLOSE = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".idle_close", true);

	private static final short IDLE_ALL = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".idle_all", Short.MAX_VALUE);

	private static final short IDLE_READ = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".idle_read", Short.MAX_VALUE);

	private static final short IDLE_WRITE = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".idle_write", Short.MAX_VALUE);

	/**
	 * Writability check
	 */
	private static final int WRITE_WATERWATER_HIGH = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".write_water_high", 65536);

	private static final int WRITE_WATERWATER_LOW = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".write_water_low", 32768);

	private static final boolean WRITE_WATER = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".write_water", false);

	/**
	 * Maximum frame length
	 */
	private static final int FRAGEMENT = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".fragment", Integer.MAX_VALUE);

	/**
	 * Local IP the server binds to
	 */
	private static final String BINDING = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".binding", "0.0.0.0");

	/**
	 * Wait-time warning threshold
	 */
	private static final int WAIT_WARN = PropertiesUtils.get(DefaultServer.class.getName().toLowerCase() + ".wait_warn", 50);

	private static final Log LOGGER = LogFactory.getLog(DefaultServer.class);

	private final LengthFieldPrepender handler_length = new LengthFieldPrepender(CodecHeader.DEFAULT);

	private final ResourceHandler handler_resource = new ResourceHandler();

	private final ExportedHandler handler_export = new ExportedHandler();

	private final InitializerFactory inits = new InitializerFactory();

	private final ServerBootstrap bootstrap = new ServerBootstrap();

	private final ThreadPoolExecutor threads;

	private final ResponseFactories response;

	private final RequestProcessor processor;

	private final ExportedContext exported;

	private final RemoteFailures failures;

	private final HeadersContext headers;

	private final QueueExecutor queue;

	private final TokenContext token;

	private final ServerHost local;

	private final Quality quality;

	private final Encoder encoder;

	private final Decoder decoder;

	private final Reject reject;

	private final Trace trace;

	public DefaultServer(Trace trace, Reject reject, Encoder encoder, Decoder decoder, Quality quality, ServerHost local, TokenContext token, QueueExecutor queue, ExportedContext exported, ResponseFactories response, HeadersContext headers, ThreadPoolExecutor threads, RequestProcessor processor, RemoteFailures failures) {
		super();
		this.processor = processor;
		this.exported = exported;
		this.failures = failures;
		this.response = response;
		this.quality = quality;
		this.threads = threads;
		this.headers = headers;
		this.encoder = encoder;
		this.decoder = decoder;
		this.reject = reject;
		this.token = token;
		this.trace = trace;
		this.local = local;
		this.queue = queue;
	}

	/**
	 * For Spring
	 * 
	 * @throws Exception
	 */
	public void init() throws Exception {
		// Server configuration (bind port, SO_REUSEADDR=true)
		this.bootstrap.group(new NioEventLoopGroup(DefaultServer.EVENTLOOP_PARENT), new NioEventLoopGroup(DefaultServer.EVENTLOOP_CHILD)).channelFactory(DefaultChannelFactory.INSTANCE_SERVER).childHandler(this.inits.factory()).option(ChannelOption.SO_REUSEADDR, true).bind(DefaultServer.BINDING, this.local.port()).sync();
		DefaultServer.LOGGER.info("Server " + this.local + " started ... ");
	}

	/**
	 * For Spring
	 * 
	 * @throws Exception
	 */
	public void destroy() throws Exception {
		this.bootstrap.group().shutdownGracefully().sync();
		this.bootstrap.childGroup().shutdownGracefully().sync();
		DefaultServer.LOGGER.warn("Server shutdown ... ");
	}

	private class InitializerFactory {

		public ChannelInitializer<SocketChannel> factory() {
			return new ChannelInitializer<SocketChannel>() {
				protected void initChannel(SocketChannel channel) throws Exception {
					channel.config().setSendBufferSize(DefaultServer.BUFFER_SEND);
					channel.config().setAllocator(PooledByteBufAllocator.DEFAULT);
					channel.config().setReceiveBufferSize(DefaultServer.BUFFER_RECV);
					// Detect dead connections
					channel.pipeline().addLast(new IdleStateHandler(DefaultServer.IDLE_READ, DefaultServer.IDLE_WRITE, DefaultServer.IDLE_ALL));
					channel.pipeline().addLast(new LengthFieldBasedFrameDecoder(DefaultServer.FRAGEMENT, 0, CodecHeader.DEFAULT, 0, CodecHeader.DEFAULT));
					// Connection control
					channel.pipeline().addLast(DefaultServer.this.handler_resource);
					// Framing
					channel.pipeline().addLast(DefaultServer.this.handler_length);
					// Local services
					channel.pipeline().addLast(DefaultServer.this.handler_export);
				}
			};
		}
	}

	/**
	 * @author kim
	 *
	 * 2016-02-17
	 */
	@Sharable
	private class ExportedHandler extends ChannelInboundHandlerAdapter {

		/**
		 * Channel write-watermark configuration
		 * 
		 * @param ctx
		 */
		private void water4config(ChannelHandlerContext ctx) {
			if (DefaultServer.WRITE_WATER) {
				ctx.channel().config().setWriteBufferLowWaterMark(DefaultServer.WRITE_WATERWATER_LOW);
				ctx.channel().config().setWriteBufferHighWaterMark(DefaultServer.WRITE_WATERWATER_HIGH);
			}
		}

		public void channelActive(ChannelHandlerContext ctx) throws Exception {
			DefaultServer.LOGGER.info("Connect active (" + ctx.channel().localAddress().toString() + " to " + ctx.channel().remoteAddress().toString() + ") ...");
			this.water4config(ctx);
			ctx.fireChannelActive();
		}

		/**
		 * @see com.kepler.host.ServerHost: its port scan probes the local service port and triggers this
		 */
		public void channelInactive(ChannelHandlerContext ctx) throws Exception {
			DefaultServer.LOGGER.info("Connect inactive (" + ctx.channel().localAddress().toString() + " to " + ctx.channel().remoteAddress().toString() + ") ...");
			ctx.fireChannelInactive();
		}

		// Any uncaught exception (e.g. OOM) must terminate the channel
		public void exceptionCaught(ChannelHandlerContext ctx, Throwable cause) throws Exception {
			if (KeplerException.class.isAssignableFrom(cause.getClass())) {
				DefaultServer.LOGGER.error(cause.getMessage(), cause);
			} else {
				DefaultServer.LOGGER.debug(cause.getMessage(), cause);
			}
			// Close the channel, triggering channelInactive
			ctx.close().addListener(ExceptionListener.listener(ctx));
		}

		@Override
		public void channelRead(ChannelHandlerContext ctx, Object message) throws Exception {
			DefaultServer.this.threads.execute(new Reply(ctx, ByteBuf.class.cast(message)));
		}

		public void userEventTriggered(ChannelHandlerContext ctx, Object evt) throws Exception {
			if (DefaultServer.IDLE_CLOSE && evt instanceof IdleStateEvent) {
				DefaultServer.LOGGER.warn("Idle (" + IdleStateEvent.class.cast(evt).state() + ") connection closed. [local=" + ctx.channel().localAddress() + "][remote=" + ctx.channel().remoteAddress() + "]");
				DefaultServer.this.quality.idle();
				ctx.close().addListener(ExceptionListener.listener(ctx));
			}
		}

		private class Reply implements Runnable, QueueRunnable {

			/**
			 * Reply creation time
			 */
			private final long created = System.currentTimeMillis();

			private final ChannelHandlerContext ctx;

			private final ByteBuf buffer;

			private Response response;

			private Request request;

			/**
			 * Reply execution start time
			 */
			private long running;

			/**
			 * Reply wait time
			 */
			private long waiting;

			private Reply(ChannelHandlerContext ctx, ByteBuf buffer) {
				super();
				this.ctx = ctx;
				this.buffer = buffer;
			}

			/**
			 * Initialise
			 * 
			 * @return
			 */
			private Reply init() throws Exception {
				// Reply execution start time
				this.running = System.currentTimeMillis();
				this.waiting = this.running - this.created;
				if (this.waiting >= DefaultServer.WAIT_WARN) {
					DefaultServer.LOGGER.warn("[wait-warn][time=" + this.waiting + "][remote=" + this.ctx.channel().remoteAddress() + "]");
				}
				// Record the wait time
				DefaultServer.this.quality.waiting(this.waiting);
				return this;
			}

			private Reply valid() throws Exception {
				// Check whether the request is rejected
				DefaultServer.this.reject.reject(this.request, this.ctx.channel().remoteAddress());
				// Validate the request
				DefaultServer.this.token.valid(this.request);
				return this;
			}

			private Reply request() throws Exception {
				// Decode the Request
				this.request = DefaultServer.this.processor.process(Request.class.cast(DefaultServer.this.decoder.decode(this.buffer)));
				// Check the timeout
				String deadline_request = this.request.get(AckFuture.TIMEOUT_PROPAGATE_KEY);
				if (!StringUtils.isEmpty(deadline_request) && (System.currentTimeMillis() > Long.valueOf(deadline_request))) {
					throw new KeplerTimeoutException("[request-timout][service=" + this.request.service() + "][remote=" + this.ctx.channel().remoteAddress() + "][deadline=" + deadline_request + "]");
				}
				return this;
			}

			private Reply response() throws Exception {
				try {
					// Copy headers to the thread so nested service calls propagate them
					DefaultServer.this.headers.set(this.request.headers());
					// Look up the service and invoke it
					Invoker invoker = DefaultServer.this.exported.get(this.request.service());
					if(invoker == null) {
						throw DefaultServer.this.failures.unknown(this.request.service());
					}
					this.response = DefaultServer.this.response.factory(this.request.serial()).response(this.request.ack(), invoker.invoke(this.request, null), this.request.serial());
					return this;
				} catch (Throwable e) {
					this.response = DefaultServer.this.response.factory(this.request.serial()).throwable(this.request.ack(), DefaultServer.this.failures.reply(this.request, e), this.request.serial());
					return this;
				} finally {
					// Remove headers so other work on the same thread does not reuse them
					DefaultServer.this.headers.release();
				}
			}

			private Reply write4trace() throws Exception {
				this.ctx.writeAndFlush(DefaultServer.this.encoder.encode(this.request.service(), this.request.method(), this.response, this.request.get(Trace.TRACE))).addListener(ExceptionListener.listener(this.ctx, this.request.get(Trace.TRACE)));
				// Record the call trace (using the original Request)
				DefaultServer.this.trace.trace(this.request, this.response, this.ctx.channel().localAddress().toString(), this.ctx.channel().remoteAddress().toString(), this.waiting, System.currentTimeMillis() - this.running, this.created);
				return this;
			}

			@Override
			public void run() {
				try {
					// Initialise and record timing information
					this.init().request().valid();
					if (!DefaultServer.this.queue.executor(this.request, this)) {
						this.running();
					}
				} catch (Throwable throwable) {
					DefaultServer.LOGGER.error(throwable.getMessage(), throwable);
				}
			}

			@Override
			public void running() {
				try {
					this.response().write4trace();
				} catch (Throwable throwable) {
					DefaultServer.LOGGER.error(throwable.getMessage(), throwable);
				}
			}
		}
	}
}
