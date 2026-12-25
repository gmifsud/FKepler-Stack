package com.kepler.connection.codec;

import java.util.HashMap;
import java.util.Map;

import com.kepler.config.PropertiesUtils;

/**
 * Framing (@see io.netty.handler.codec.LengthFieldBasedFrameDecoder)
 * 
 * @author kim 2015-07-08
 */
public enum CodecHeader {

	ONE, TWO, FOUR, EIGHT;

	/**
	 * Byte width of the frame length field
	 */
	private static final CodecHeader CODEC = CodecHeader.valueOf(PropertiesUtils.get(CodecHeader.class.getName().toLowerCase() + ".codec", CodecHeader.FOUR.toString()));

	private static final Map<CodecHeader, Integer> MAPPING = new HashMap<CodecHeader, Integer>();

	static {
		CodecHeader.MAPPING.put(ONE, 1);
		CodecHeader.MAPPING.put(TWO, 2);
		CodecHeader.MAPPING.put(FOUR, 4);
		CodecHeader.MAPPING.put(EIGHT, 8);
	}

	public static final int DEFAULT = CodecHeader.CODEC.code();

	public int code() {
		return CodecHeader.MAPPING.get(this).intValue();
	}
}
