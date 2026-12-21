package com.kepler.testing;

import com.kepler.connection.codec.CodecHeader;

import io.netty.handler.codec.LengthFieldBasedFrameDecoder;
import io.netty.handler.codec.LengthFieldPrepender;

/**
 * Frame handlers configured exactly as the production pipelines build them. The pipelines are assembled inside private initialisers,
 * so this mirrors their arguments rather than reusing the instances:
 * <ul>
 * <li>inbound: DefaultServer.java:179 and DefaultConnect.java:493 (max frame length defaults to Integer.MAX_VALUE in both);</li>
 * <li>outbound: DefaultServer.java:94 and DefaultConnect.java:207.</li>
 * </ul>
 * DefaultConnectAckTest drives the client pipeline itself, so a drift on the client side fails there as well.
 */
public final class Framing {

	private Framing() {
	}

	public static LengthFieldBasedFrameDecoder inbound() {
		return new LengthFieldBasedFrameDecoder(Integer.MAX_VALUE, 0, CodecHeader.DEFAULT, 0, CodecHeader.DEFAULT);
	}

	public static LengthFieldPrepender outbound() {
		return new LengthFieldPrepender(CodecHeader.DEFAULT);
	}
}
