package com.kepler.connection.stream;

import java.io.IOException;
import java.io.InputStream;

import io.netty.buffer.ByteBuf;

/**
 * @author KimShen
 *
 */
public class WrapInputStream extends InputStream {

	/**
	 * Current data buffer
	 */
	private ByteBuf buffer;

	/**
	 * Number of readable bytes
	 */
	private int readable;

	/**
	 * Current read position
	 */
	private int position;

	public WrapInputStream(ByteBuf buffer) {
		this.readable = (this.buffer = buffer).readableBytes();
	}

	/**
	 * Bounds check
	 * 
	 * @param dest
	 * @param offset
	 * @param length
	 */
	private void valid(byte[] dest, int offset, int length) {
		if (dest == null) {
			throw new NullPointerException();
		} else if (offset < 0 || length < 0 || length > dest.length - offset) {
			throw new IndexOutOfBoundsException();
		}
	}

	public int read() {
		if (this.readable > this.position) {
			int read = this.buffer.readByte() & 0xff;
			this.position++;
			return read;
		} else {
			return -1;
		}
	}

	public int read(byte[] dest) {
		return this.read(dest, 0, dest.length);
	}

	public int read(byte[] dest, int offset, int length) {
		this.valid(dest, offset, length);
		// Anything left to read?
		if (this.position >= this.readable) {
			return -1;
		}
		// Remaining readable bytes
		int available = this.readable - this.position;
		// Length actually allowed for this read
		int length4actual = length > available ? available : length;
		if (length4actual <= 0) {
			return -1;
		}
		this.buffer.readBytes(dest, 0, length4actual);
		this.position += length4actual;
		return length4actual;
	}

	public int available() throws IOException {
		return this.buffer.readableBytes();
	}
}