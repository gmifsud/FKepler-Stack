package com.kepler.connection.codec;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertInstanceOf;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.DisplayName;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

import com.kepler.header.impl.LazyHeaders;
import com.kepler.protocol.Request;
import com.kepler.protocol.Response;
import com.kepler.service.Service;
import com.kepler.testing.CodecBeans;
import com.kepler.testing.Framing;

import io.netty.buffer.ByteBuf;
import io.netty.buffer.Unpooled;
import io.netty.channel.embedded.EmbeddedChannel;

/**
 * Frame codec at the Netty channel boundary: production Encoder/Decoder beans plus the production framing handlers, driven through
 * EmbeddedChannel. The sending side writes outbound through the length prepender; the receiving side reads inbound through the frame
 * decoder, exactly as the bytes cross a socket.
 */
class FrameCodecTest {

	private static final Service SERVICE = new Service("com.kepler.test.EchoService", "1.0.0");

	private final List<EmbeddedChannel> channels = new ArrayList<EmbeddedChannel>();

	@AfterEach
	void close() {
		for (EmbeddedChannel channel : this.channels) {
			channel.finishAndReleaseAll();
		}
	}

	private EmbeddedChannel sender() {
		EmbeddedChannel channel = new EmbeddedChannel(Framing.outbound());
		this.channels.add(channel);
		return channel;
	}

	private EmbeddedChannel receiver() {
		EmbeddedChannel channel = new EmbeddedChannel(Framing.inbound());
		this.channels.add(channel);
		return channel;
	}

	private static Request request(byte serial, byte[] ack, Object... args) {
		Class<?>[] types = new Class<?>[args.length];
		for (int index = 0; index < args.length; index++) {
			types[index] = args[index].getClass();
		}
		return CodecBeans.REQUESTS.factory(serial).request(new LazyHeaders(), FrameCodecTest.SERVICE, "echo", false, args, types, ack, serial);
	}

	/**
	 * Encode and send one message through the sender's pipeline; return the bytes that would go on the wire.
	 */
	private ByteBuf wire(Encoder encoder, Object message) throws Exception {
		EmbeddedChannel sender = this.sender();
		assertTrue(sender.writeOutbound(encoder.encode(FrameCodecTest.SERVICE, "echo", message)));
		ByteBuf wire = (ByteBuf) sender.readOutbound();
		// LengthFieldPrepender may emit the header and payload as separate buffers: join them as the socket would
		ByteBuf rest;
		while ((rest = (ByteBuf) sender.readOutbound()) != null) {
			wire = Unpooled.wrappedBuffer(wire, rest);
		}
		return wire;
	}

	@ParameterizedTest(name = "serial={0}")
	@ValueSource(bytes = { 0, 1, 2 })
	@DisplayName("CODEC-001: a request crosses the frame boundary intact for Hessian 1, Hessian 2 and Jackson")
	void requestRoundTrip(byte serial) throws Exception {
		byte[] ack = { 7, 1, serial };
		ByteBuf wire = this.wire(CodecBeans.REQUEST_ENCODER, FrameCodecTest.request(serial, ack, "ping", Integer.valueOf(42)));

		// Wire format: CodecHeader.DEFAULT-byte big-endian length, then the payload whose first byte is the serial ID
		assertEquals(4, CodecHeader.DEFAULT);
		assertEquals(wire.readableBytes() - CodecHeader.DEFAULT, wire.getInt(0));
		assertEquals(serial, wire.getByte(CodecHeader.DEFAULT));

		EmbeddedChannel receiver = this.receiver();
		assertTrue(receiver.writeInbound(wire));
		Request decoded = (Request) CodecBeans.REQUEST_DECODER.decode((ByteBuf) receiver.readInbound());
		assertNull(receiver.readInbound());

		assertEquals(FrameCodecTest.SERVICE, decoded.service());
		assertEquals("echo", decoded.method());
		assertArrayEquals(ack, decoded.ack());
		assertArrayEquals(new Object[] { "ping", Integer.valueOf(42) }, decoded.args());
		assertFalse(decoded.async());
	}

	@ParameterizedTest(name = "serial={0}")
	@ValueSource(bytes = { 0, 1, 2 })
	@DisplayName("CODEC-002: a response crosses the frame boundary with its ACK and value for Hessian 1, Hessian 2 and Jackson")
	void responseRoundTrip(byte serial) throws Exception {
		byte[] ack = { 9, 9, serial };
		ByteBuf wire = this.wire(CodecBeans.RESPONSE_ENCODER, CodecBeans.RESPONSES.factory(serial).response(ack, "pong", serial));

		EmbeddedChannel receiver = this.receiver();
		assertTrue(receiver.writeInbound(wire));
		Response decoded = (Response) CodecBeans.RESPONSE_DECODER.decode((ByteBuf) receiver.readInbound());

		assertArrayEquals(ack, decoded.ack());
		assertTrue(decoded.valid());
		assertEquals("pong", decoded.response());
	}

	@ParameterizedTest(name = "serial={0}")
	@ValueSource(bytes = { 0, 1, 2 })
	@DisplayName("CODEC-003: a failure response crosses the frame boundary with its exception type and message for Hessian 1, Hessian 2 and Jackson")
	void failureResponseRoundTrip(byte serial) throws Exception {
		byte[] ack = { 3, 3, serial };
		ByteBuf wire = this.wire(CodecBeans.RESPONSE_ENCODER, CodecBeans.RESPONSES.factory(serial).throwable(ack, new IllegalStateException("boom"), serial));

		EmbeddedChannel receiver = this.receiver();
		assertTrue(receiver.writeInbound(wire));
		Response decoded = (Response) CodecBeans.RESPONSE_DECODER.decode((ByteBuf) receiver.readInbound());

		assertArrayEquals(ack, decoded.ack());
		assertFalse(decoded.valid());
		assertInstanceOf(IllegalStateException.class, decoded.throwable());
		assertEquals("boom", decoded.throwable().getMessage());
	}

	@ParameterizedTest(name = "serial={0}")
	@ValueSource(bytes = { 0, 1, 2 })
	@DisplayName("CODEC-007: a successful null result crosses the frame boundary for Hessian 1, Hessian 2 and Jackson")
	void nullResultRoundTrip(byte serial) throws Exception {
		byte[] ack = { 5, 5, serial };
		ByteBuf wire = this.wire(CodecBeans.RESPONSE_ENCODER, CodecBeans.RESPONSES.factory(serial).response(ack, null, serial));

		EmbeddedChannel receiver = this.receiver();
		assertTrue(receiver.writeInbound(wire));
		Response decoded = (Response) CodecBeans.RESPONSE_DECODER.decode((ByteBuf) receiver.readInbound());

		assertArrayEquals(ack, decoded.ack());
		assertTrue(decoded.valid());
		assertNull(decoded.response());
	}

	/**
	 * Payload of a Hessian request for EchoService.echo("ping") with ACK {1} and no headers, assembled from the envelope order in
	 * HessianSerial.RequestSerializer (length word, headers, per argument a type flag then the value, then service, version, catalogue,
	 * method and ACK) and the Hessian 1.0 / 2.0 grammars. It does not come from the encoder under test.
	 */
	private static byte[] golden(byte serial) {
		java.io.ByteArrayOutputStream out = new java.io.ByteArrayOutputStream();
		// int 1: args = 1, headers = 0 (Hessian 1: 'I' b32; Hessian 2: compact int, 0x90 + value)
		FrameCodecTest.bytes(out, serial == 0 ? new byte[] { 'I', 0, 0, 0, 1 } : new byte[] { (byte) 0x91 });
		// Type flag: argument class equals the declared type ('T' = true in both grammars)
		out.write('T');
		for (String each : new String[] { "ping", "com.kepler.test.EchoService", "1.0.0", "", "echo" }) {
			byte[] utf8 = each.getBytes(java.nio.charset.StandardCharsets.UTF_8);
			// Hessian 1: 'S' b16 <utf8>; Hessian 2 (length < 32): one length byte, then <utf8>
			FrameCodecTest.bytes(out, serial == 0 ? new byte[] { 'S', 0, (byte) utf8.length } : new byte[] { (byte) utf8.length });
			FrameCodecTest.bytes(out, utf8);
		}
		// ACK {1}: Hessian 1: 'B' b16 <bytes>; Hessian 2 (length < 16): 0x20 + length, then <bytes>
		FrameCodecTest.bytes(out, serial == 0 ? new byte[] { 'B', 0, 1, 1 } : new byte[] { 0x21, 1 });
		return out.toByteArray();
	}

	private static void bytes(java.io.ByteArrayOutputStream out, byte[] bytes) {
		out.write(bytes, 0, bytes.length);
	}

	@ParameterizedTest(name = "serial={0}")
	@ValueSource(bytes = { 0, 1 })
	@DisplayName("CODEC-006: Hessian 1 and Hessian 2 requests match golden bytes from the envelope order and the Hessian grammars, and a golden frame decodes")
	void hessianWireLayout(byte serial) throws Exception {
		byte[] golden = FrameCodecTest.golden(serial);

		ByteBuf wire = this.wire(CodecBeans.REQUEST_ENCODER, FrameCodecTest.request(serial, new byte[] { 1 }, "ping"));
		try {
			byte[] payload = new byte[wire.readableBytes() - CodecHeader.DEFAULT - 1];
			wire.getBytes(CodecHeader.DEFAULT + 1, payload);
			assertArrayEquals(golden, payload);
		} finally {
			wire.release();
		}

		// A frame built by hand from the golden payload decodes to the request it describes
		ByteBuf frame = Unpooled.buffer().writeInt(golden.length + 1).writeByte(serial).writeBytes(golden);
		EmbeddedChannel receiver = this.receiver();
		assertTrue(receiver.writeInbound(frame));
		Request decoded = (Request) CodecBeans.REQUEST_DECODER.decode((ByteBuf) receiver.readInbound());
		assertEquals(FrameCodecTest.SERVICE, decoded.service());
		assertEquals("echo", decoded.method());
		assertArrayEquals(new byte[] { 1 }, decoded.ack());
		assertArrayEquals(new Object[] { "ping" }, decoded.args());
	}

	@Test
	@DisplayName("CODEC-004: a frame delivered one byte per read is emitted once, only after its last byte")
	void fragmentedFrame() throws Exception {
		ByteBuf wire = this.wire(CodecBeans.REQUEST_ENCODER, FrameCodecTest.request((byte) 1, new byte[] { 4 }, "fragmented"));
		EmbeddedChannel receiver = this.receiver();
		try {
			int total = wire.readableBytes();
			for (int index = 0; index < total - 1; index++) {
				receiver.writeInbound(wire.readSlice(1).retain());
				assertNull(receiver.readInbound(), "frame emitted early, after " + (index + 1) + " of " + total + " bytes");
			}
			assertTrue(receiver.writeInbound(wire.readSlice(1).retain()));
		} finally {
			wire.release();
		}
		Request decoded = (Request) CodecBeans.REQUEST_DECODER.decode((ByteBuf) receiver.readInbound());
		assertNull(receiver.readInbound());
		assertArrayEquals(new Object[] { "fragmented" }, decoded.args());
	}

	@Test
	@DisplayName("CODEC-005: several frames coalesced into one read are split back into separate messages, in order")
	void coalescedFrames() throws Exception {
		ByteBuf wire = Unpooled.wrappedBuffer(this.wire(CodecBeans.REQUEST_ENCODER, FrameCodecTest.request((byte) 1, new byte[] { 1 }, "first")), this.wire(CodecBeans.REQUEST_ENCODER, FrameCodecTest.request((byte) 1, new byte[] { 2 }, "second")), this.wire(CodecBeans.REQUEST_ENCODER, FrameCodecTest.request((byte) 1, new byte[] { 3 }, "third")));
		EmbeddedChannel receiver = this.receiver();
		assertTrue(receiver.writeInbound(wire));

		String[] expected = { "first", "second", "third" };
		for (int index = 0; index < expected.length; index++) {
			Request decoded = (Request) CodecBeans.REQUEST_DECODER.decode((ByteBuf) receiver.readInbound());
			assertArrayEquals(new byte[] { (byte) (index + 1) }, decoded.ack());
			assertArrayEquals(new Object[] { expected[index] }, decoded.args());
		}
		assertNull(receiver.readInbound());
	}
}
