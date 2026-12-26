package oracle;

import java.io.File;
import java.io.FileInputStream;
import java.io.InputStream;
import java.net.InetSocketAddress;
import java.util.Properties;
import java.util.TreeMap;
import java.util.concurrent.CountDownLatch;

import org.apache.zookeeper.server.NIOServerCnxnFactory;
import org.apache.zookeeper.server.ZooKeeperServer;
import org.springframework.context.support.ClassPathXmlApplicationContext;

import com.kepler.KeplerRemoteException;
import com.kepler.KeplerValidateException;
import com.kepler.generic.reflect.GenericService;
import com.kepler.header.HeadersContext;
import com.kepler.trace.Trace;

/**
 * The Java side of the interoperability tests. Lines that start with an upper-case keyword are read by the .NET harness.
 */
public class Main {

	private static final long READY_MILLIS = 40000;

	public static void main(String[] args) {
		try {
			Main.command(args);
		} catch (Throwable e) {
			e.printStackTrace();
			// Kepler leaves non-daemon threads running, so a plain return would hang
			System.exit(1);
		}
	}

	private static void command(String[] args) throws Exception {
		switch (args[0]) {
		case "zk":
			Main.zookeeper(new File(args[1]), Integer.parseInt(args[2]));
			break;
		case "provider":
			Main.provider("oracle-provider.xml");
			break;
		case "hop":
			// first or last
			Main.provider("oracle-hop-" + args[1] + ".xml");
			break;
		case "cluster":
			Main.provider("oracle-cluster.xml");
			break;
		case "chain":
			Main.chain();
			break;
		case "table":
			Main.client((service, generic) -> new Table(service, generic).run());
			break;
		case "generics":
			Main.client((service, generic) -> new Generics(generic).run());
			break;
		case "bench":
			Main.client((service, generic) -> Bench.run(service, Integer.parseInt(args[1]), Integer.parseInt(args[2]), Integer.parseInt(args[3])));
			break;
		case "once":
			Main.once();
			break;
		case "load":
			Main.client((service, generic) -> Load.run(service, Integer.parseInt(args[1]), Integer.parseInt(args[2])));
			break;
		case "props":
			for (int index = 1; index < args.length; index++) {
				Main.properties(args[index]);
			}
			break;
		case "nodes":
			Nodes.run(args[1], args[2]);
			break;
		case "entries":
			Entries.run(args[1], args[2], args[3]);
			break;
		case "push":
			Entries.push(args[1], args[2], args[3], args[4], args[5], args[6]);
			break;
		case "codec":
			Codec.run(Byte.parseByte(args[1]), args[2]);
			break;
		default:
			throw new IllegalArgumentException(args[0]);
		}
	}

	private interface Client {
		void run(OracleService service, GenericService generic) throws Exception;
	}

	private static void client(Client client) throws Exception {
		ClassPathXmlApplicationContext context = new ClassPathXmlApplicationContext("oracle-consumer.xml");
		OracleService service = (OracleService) context.getBean("oracle");
		Main.ready(service);
		client.run(service, context.getBean(GenericService.class));
		System.out.println("DONE");
		// Kepler leaves non-daemon threads running
		System.exit(0);
	}

	private static void provider(String context) throws Exception {
		new ClassPathXmlApplicationContext(context);
		System.out.println("READY");
		new CountDownLatch(1).await();
	}

	/** Calls the first node of a chain, and prints the trace that it began and what each node saw of it. */
	private static void chain() throws Exception {
		ClassPathXmlApplicationContext context = new ClassPathXmlApplicationContext("oracle-hop-client.xml");
		Hop first = context.getBean(Hop.class);
		long end = System.currentTimeMillis() + Main.READY_MILLIS;
		while (true) {
			try {
				String seen = first.pass("");
				System.out.println("CHAIN " + context.getBean(HeadersContext.class).get().get(Trace.TRACE) + " " + seen);
				System.exit(0);
			} catch (Exception e) {
				if (System.currentTimeMillis() > end) {
					throw e;
				}
				Thread.sleep(200);
			}
		}
	}

	/** Prints the first answer that comes from a provider, a failure included. */
	private static void once() throws Exception {
		OracleService service = (OracleService) new ClassPathXmlApplicationContext("oracle-consumer.xml").getBean("oracle");
		long end = System.currentTimeMillis() + Main.READY_MILLIS;
		String answer = null;
		while (answer == null) {
			try {
				answer = service.text("hi");
			} catch (KeplerRemoteException | KeplerValidateException e) {
				answer = e.toString();
			} catch (Exception e) {
				if (System.currentTimeMillis() > end) {
					throw e;
				}
				Thread.sleep(200);
			}
		}
		System.out.println("ONCE " + answer);
		System.exit(0);
	}

	/** Waits until a provider is discovered and connected. */
	private static void ready(OracleService service) throws Exception {
		long end = System.currentTimeMillis() + Main.READY_MILLIS;
		while (true) {
			try {
				service.text("ready");
				return;
			} catch (Exception e) {
				if (System.currentTimeMillis() > end) {
					throw e;
				}
				Thread.sleep(200);
			}
		}
	}

	private static void zookeeper(File data, int port) throws Exception {
		ZooKeeperServer server = new ZooKeeperServer(data, data, 500);
		NIOServerCnxnFactory factory = new NIOServerCnxnFactory();
		factory.configure(new InetSocketAddress("127.0.0.1", port), 100);
		factory.startup(server);
		System.out.println("READY " + factory.getLocalPort());
		factory.join();
	}

	/** Prints a .properties file as Java reads it. Keys and values are hex-encoded UTF-16. */
	private static void properties(String file) throws Exception {
		Properties properties = new Properties();
		String error = null;
		try (InputStream input = new FileInputStream(file)) {
			properties.load(input);
		} catch (IllegalArgumentException e) {
			error = "malformed";
		}
		StringBuilder line = new StringBuilder("PROPS ").append(file).append('\t');
		if (error != null) {
			line.append(error);
		} else {
			for (Object key : new TreeMap<Object, Object>(properties).keySet()) {
				line.append(Main.hex(String.valueOf(key))).append('=').append(Main.hex(properties.getProperty(String.valueOf(key)))).append(';');
			}
		}
		System.out.println(line);
	}

	private static String hex(String value) {
		StringBuilder hex = new StringBuilder();
		for (char each : value.toCharArray()) {
			hex.append(String.format("%04x", (int) each));
		}
		return hex.toString();
	}
}
