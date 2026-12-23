package com.kepler.testing;

import org.springframework.context.support.ClassPathXmlApplicationContext;

import com.kepler.connection.codec.Decoder;
import com.kepler.connection.codec.Encoder;
import com.kepler.protocol.RequestFactories;
import com.kepler.protocol.ResponseFactories;
import com.kepler.serial.Serials;

/**
 * Codec beans wired by the production Spring XML (serial, protocol and codec modules, see kepler-test-codec.xml), so tests exercise the
 * same Encoder, Decoder, Serials and Protocols graph as a running node. One context per test JVM: the beans are stateless apart from
 * Encoder's buffer-size estimates.
 */
public final class CodecBeans {

	private static final ClassPathXmlApplicationContext CONTEXT = new ClassPathXmlApplicationContext("kepler-test-codec.xml");

	public static final Encoder REQUEST_ENCODER = CodecBeans.CONTEXT.getBean("kepler.codec.encoder.request", Encoder.class);

	public static final Decoder REQUEST_DECODER = CodecBeans.CONTEXT.getBean("kepler.codec.decoder.request", Decoder.class);

	public static final Encoder RESPONSE_ENCODER = CodecBeans.CONTEXT.getBean("kepler.codec.encoder.response", Encoder.class);

	public static final Decoder RESPONSE_DECODER = CodecBeans.CONTEXT.getBean("kepler.codec.decoder.response", Decoder.class);

	public static final RequestFactories REQUESTS = CodecBeans.CONTEXT.getBean("kepler.protocol.request", RequestFactories.class);

	public static final ResponseFactories RESPONSES = CodecBeans.CONTEXT.getBean("kepler.protocol.response", ResponseFactories.class);

	public static final Serials SERIALS = CodecBeans.CONTEXT.getBean("kepler.serials", Serials.class);

	private CodecBeans() {
	}
}
