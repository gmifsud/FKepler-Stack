package oracle;

import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Paths;
import java.time.LocalDateTime;

import com.kepler.header.Headers;
import com.kepler.protocol.Request;
import com.kepler.protocol.RequestFactories;
import com.kepler.protocol.RequestFactory;
import com.kepler.protocol.Response;
import com.kepler.protocol.ResponseFactories;
import com.kepler.protocol.ResponseFactory;
import com.kepler.protocol.impl.DefaultRequest;
import com.kepler.protocol.impl.DefaultResponse;
import com.kepler.serial.hessian.Hessian1Serial;
import com.kepler.serial.hessian.Hessian2Serial;
import com.kepler.serial.hessian.HessianSerial;
import com.kepler.service.Service;

/**
 * Sends payloads through Kepler's own codec. Each line of the file is a request in hex, without its serial byte. Prints
 * "REQ hex" (the request, decoded and encoded again) and "RSP hex" (a reply with its first argument), or "ERR text".
 * Ends with "LOCAL hex", a reply with a LocalDateTime that has a fraction of a second.
 */
class Codec {

	static void run(byte serial, String file) throws Exception {
		HessianSerial codec = serial == Hessian1Serial.SERIAL ? new Hessian1Serial(Codec.responses(), Codec.requests()) : new Hessian2Serial(Codec.responses(), Codec.requests());
		for (String line : Files.readAllLines(Paths.get(file), StandardCharsets.US_ASCII)) {
			try {
				Request request = codec.input(Codec.bytes(line), Request.class);
				String again = Codec.hex(codec.output(request, Request.class));
				Response response = new DefaultResponse(serial, request.ack(), request.args()[0]);
				String reply = Codec.hex(codec.output(response, Response.class));
				System.out.println("REQ " + again);
				System.out.println("RSP " + reply);
			} catch (Throwable e) {
				Throwable root = e;
				while (root.getCause() != null && root.getCause() != root) {
					root = root.getCause();
				}
				System.out.println("ERR " + root);
			}
		}
		Response local = new DefaultResponse(serial, new byte[4], LocalDateTime.of(2026, 1, 2, 3, 4, 5, 123000000));
		System.out.println("LOCAL " + Codec.hex(codec.output(local, Response.class)));
	}

	private static RequestFactories requests() {
		return serial -> new RequestFactory() {

			public Request request(Headers headers, Service service, String method, boolean async, Object[] args, Class<?>[] types, byte[] ack, byte serial) {
				return new DefaultRequest(ack, headers, service, method, async, args, types, serial);
			}

			public Request request(Headers headers, Service service, Method method, boolean async, Object[] args, byte[] ack, byte serial) {
				return new DefaultRequest(ack, headers, service, method, async, args, serial);
			}

			public Request request(Request request, byte[] ack, Object[] args) {
				return new DefaultRequest(request, ack, args);
			}

			public Request request(Request request, byte[] ack, boolean async) {
				return new DefaultRequest(request, ack, async);
			}

			public Request request(Request request, byte[] ack) {
				return new DefaultRequest(request, ack);
			}

			public byte serial() {
				return serial;
			}
		};
	}

	private static ResponseFactories responses() {
		return serial -> new ResponseFactory() {

			public Response response(byte[] ack, Object response, byte serial) {
				return new DefaultResponse(serial, ack, response);
			}

			public Response throwable(byte[] ack, Throwable throwable, byte serial) {
				return new DefaultResponse(serial, ack, throwable);
			}

			public byte serial() {
				return serial;
			}
		};
	}

	private static byte[] bytes(String hex) {
		byte[] bytes = new byte[hex.length() / 2];
		for (int index = 0; index < bytes.length; index++) {
			bytes[index] = (byte) Integer.parseInt(hex.substring(index * 2, index * 2 + 2), 16);
		}
		return bytes;
	}

	private static String hex(byte[] bytes) {
		StringBuilder hex = new StringBuilder();
		for (byte each : bytes) {
			hex.append(Character.forDigit(each >> 4 & 15, 16)).append(Character.forDigit(each & 15, 16));
		}
		return hex.toString();
	}
}
