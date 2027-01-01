package shop;

import java.io.File;
import java.io.IOException;
import java.net.InetSocketAddress;
import java.util.concurrent.CountDownLatch;

import org.apache.zookeeper.server.NIOServerCnxnFactory;
import org.apache.zookeeper.server.ZooKeeperServer;
import org.springframework.context.support.ClassPathXmlApplicationContext;

/**
 * Runs <code>zookeeper (directory)</code>, or an instance with the services of <code>(name).xml</code>. Prints READY, and ends when its
 * standard input does: then the shop has stopped it, or is gone itself.
 */
public class Main {

	private static final long STOP_MILLIS = 5000;

	public static void main(String[] args) throws Exception {
		if (args[0].equals("zookeeper")) {
			File data = new File(args[1]);
			NIOServerCnxnFactory factory = new NIOServerCnxnFactory();
			factory.configure(new InetSocketAddress("127.0.0.1", 0), 100);
			factory.startup(new ZooKeeperServer(data, data, 500));
			System.out.println("READY " + factory.getLocalPort());
			Main.awaitEnd();
		} else {
			CountDownLatch end = new CountDownLatch(1);
			Thread watch = new Thread(() -> Main.watch(end));
			watch.setDaemon(true);
			watch.start();
			ClassPathXmlApplicationContext context = new ClassPathXmlApplicationContext(args[0] + ".xml");
			System.out.println("READY");
			end.await();
			context.close();
		}
		Runtime.getRuntime().halt(0);
	}

	private static void awaitEnd() throws IOException {
		while (System.in.read() >= 0) {
			// Nobody writes anything that matters
		}
	}

	/**
	 * From the first moment, because both starting and closing wait for ZooKeeper, and for ever if that is gone as well
	 */
	private static void watch(CountDownLatch end) {
		try {
			Main.awaitEnd();
			end.countDown();
			Thread.sleep(Main.STOP_MILLIS);
		} catch (IOException | InterruptedException e) {
			// Then at once
		}
		Runtime.getRuntime().halt(1);
	}
}
