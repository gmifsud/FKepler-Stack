package oracle;

import java.io.PrintStream;
import java.util.Map;
import java.util.TreeMap;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

import org.apache.zookeeper.Watcher.Event.KeeperState;
import org.apache.zookeeper.ZooKeeper;

import com.kepler.host.HostStatus;
import com.kepler.serial.hessian.Hessian1Serial;

/** Reads what a node shows of itself, or changes its settings, as another Java program would. It prints "STATUS sid|pid|...", "FACT key=value" and "CONFIG key=value". */
class Entries {

	/** Changes one setting of a node, as a tool would that reads all of them, changes a line, and writes all of them back. */
	static void push(String hosts, String root, String sid, String credential, String name, String value) throws Exception {
		ZooKeeper zoo = Entries.connect(hosts);
		zoo.addAuthInfo("digest", credential.getBytes("UTF-8"));
		Hessian1Serial serial = new Hessian1Serial(null, null);
		String path = root + "_configs/" + sid;
		// The node may have just started
		for (long end = System.currentTimeMillis() + 20000; zoo.exists(path, false) == null && System.currentTimeMillis() < end;) {
			Thread.sleep(50);
		}
		@SuppressWarnings("unchecked")
		Map<String, String> settings = serial.input(zoo.getData(path, false, null), Map.class);
		settings.put(name, value);
		zoo.setData(path, serial.output(settings, Map.class), -1);
		zoo.close();
		System.exit(0);
	}

	private static ZooKeeper connect(String hosts) throws Exception {
		CountDownLatch connected = new CountDownLatch(1);
		ZooKeeper zoo = new ZooKeeper(hosts, 30000, event -> {
			if (event.getState() == KeeperState.SyncConnected) {
				connected.countDown();
			}
		});
		if (!connected.await(20, TimeUnit.SECONDS)) {
			throw new IllegalStateException("No ZooKeeper at " + hosts);
		}
		return zoo;
	}

	static void run(String hosts, String root, String sid) throws Exception {
		ZooKeeper zoo = Entries.connect(hosts);
		PrintStream output = new PrintStream(System.out, true, "UTF-8");
		Hessian1Serial serial = new Hessian1Serial(null, null);
		HostStatus status = serial.input(zoo.getData(root + "_status/" + sid, false, null), HostStatus.class);
		output.println("STATUS " + String.join("|", status.getSid(), status.getPid(), status.getHost(), status.getPort(), status.getGroup(), status.getApplication()));
		for (Map.Entry<String, Object> each : new TreeMap<String, Object>(status.getStatus()).entrySet()) {
			output.println("FACT " + each.getKey() + "=" + each.getValue() + " " + each.getValue().getClass().getSimpleName());
		}
		@SuppressWarnings("unchecked")
		Map<String, String> settings = serial.input(zoo.getData(root + "_configs/" + sid, false, null), Map.class);
		for (Map.Entry<String, String> each : new TreeMap<String, String>(settings).entrySet()) {
			output.println("CONFIG " + each.getKey() + "=" + each.getValue());
		}
		zoo.close();
		System.exit(0);
	}
}
