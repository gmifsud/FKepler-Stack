package oracle;

import java.io.PrintStream;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

import org.apache.zookeeper.Watcher.Event.KeeperState;
import org.apache.zookeeper.ZooKeeper;

import com.kepler.host.impl.ServerHost;
import com.kepler.serial.hessian.Hessian1Serial;
import com.kepler.service.ServiceInstance;

/** Reads instances as a Java consumer does (ZkContext.RefreshRunnable), and prints every field: "NODE service|version|...". */
class Nodes {

	static void run(String hosts, String path) throws Exception {
		CountDownLatch connected = new CountDownLatch(1);
		ZooKeeper zoo = new ZooKeeper(hosts, 30000, event -> {
			if (event.getState() == KeeperState.SyncConnected) {
				connected.countDown();
			}
		});
		if (!connected.await(20, TimeUnit.SECONDS)) {
			throw new IllegalStateException("No ZooKeeper at " + hosts);
		}
		PrintStream output = new PrintStream(System.out, true, "UTF-8");
		Hessian1Serial serial = new Hessian1Serial(null, null);
		for (String node : zoo.getChildren(path, false)) {
			ServiceInstance instance = serial.input(zoo.getData(path + "/" + node, false, null), ServiceInstance.class);
			ServerHost host = instance.host();
			// Java computes this for every instance it keeps, and fails if a field is missing
			host.hashCode();
			output.println("NODE " + String.join("|", instance.service(), instance.version(), instance.catalog(), host.host(), "" + host.port(), host.pid(), host.sid(), host.tag(), "" + host.priority(), host.token(), host.location(), host.name(), host.group(), "" + host.feature()));
		}
		zoo.close();
		System.exit(0);
	}
}
