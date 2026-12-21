package com.kepler.testing;

import java.net.InetSocketAddress;
import java.util.concurrent.BlockingQueue;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.TimeUnit;

import com.kepler.protocol.Request;
import com.kepler.protocol.Response;

import io.netty.bootstrap.ServerBootstrap;
import io.netty.buffer.ByteBuf;
import io.netty.channel.Channel;
import io.netty.channel.ChannelHandlerContext;
import io.netty.channel.ChannelInboundHandlerAdapter;
import io.netty.channel.ChannelInitializer;
import io.netty.channel.nio.NioEventLoopGroup;
import io.netty.channel.socket.SocketChannel;
import io.netty.channel.socket.nio.NioServerSocketChannel;

/**
 * A remote node on a real loopback socket, speaking the production wire format: production framing, request Decoder and response
 * Encoder. It decodes each inbound request and queues it; the test decides whether, when and in which order to reply. This keeps
 * timing in the test's hands, which the server-side request pipeline (DefaultServer) would not.
 */
public final class ScriptedPeer implements AutoCloseable {

	private final BlockingQueue<Inbound> inbound = new LinkedBlockingQueue<Inbound>();

	private final NioEventLoopGroup group = new NioEventLoopGroup(1);

	private final Channel server;

	public ScriptedPeer() throws InterruptedException {
		this.server = new ServerBootstrap().group(this.group).channel(NioServerSocketChannel.class).childHandler(new ChannelInitializer<SocketChannel>() {
			@Override
			protected void initChannel(SocketChannel channel) {
				channel.pipeline().addLast(Framing.inbound());
				channel.pipeline().addLast(Framing.outbound());
				channel.pipeline().addLast(new ChannelInboundHandlerAdapter() {
					@Override
					public void channelRead(ChannelHandlerContext ctx, Object message) throws Exception {
						Request request = Request.class.cast(CodecBeans.REQUEST_DECODER.decode(ByteBuf.class.cast(message)));
						ScriptedPeer.this.inbound.add(new Inbound(ctx.channel(), request));
					}
				});
			}
		}).bind("127.0.0.1", 0).sync().channel();
	}

	public int port() {
		return InetSocketAddress.class.cast(this.server.localAddress()).getPort();
	}

	/**
	 * Next request received, or null if none arrives within the wait.
	 */
	public Inbound next(long wait, TimeUnit unit) throws InterruptedException {
		return this.inbound.poll(wait, unit);
	}

	@Override
	public void close() throws Exception {
		this.server.close().sync();
		this.group.shutdownGracefully(0, 2, TimeUnit.SECONDS).sync();
	}

	public static final class Inbound {

		private final Channel channel;

		private final Request request;

		private Inbound(Channel channel, Request request) {
			this.channel = channel;
			this.request = request;
		}

		public Request request() {
			return this.request;
		}

		public void reply(Object value) throws Exception {
			this.write(CodecBeans.RESPONSES.factory(this.request.serial()).response(this.request.ack(), value, this.request.serial()));
		}

		public void fail(Throwable throwable) throws Exception {
			this.write(CodecBeans.RESPONSES.factory(this.request.serial()).throwable(this.request.ack(), throwable, this.request.serial()));
		}

		private void write(Response response) throws Exception {
			this.channel.writeAndFlush(CodecBeans.RESPONSE_ENCODER.encode(this.request.service(), this.request.method(), response)).sync();
		}
	}
}
