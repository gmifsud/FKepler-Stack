package oracle;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

import com.kepler.annotation.Autowired;
import com.kepler.config.PropertiesUtils;

@Autowired
public class ClusterImpl implements Cluster {

	private static final String SID = PropertiesUtils.get("com.kepler.host.impl.serverhost.sid", "");

	private static final long LATE = 4000;

	private final List<String> told = Collections.synchronizedList(new ArrayList<String>());

	public List<String> seen(String text) {
		List<String> lines = new ArrayList<String>();
		lines.add(ClusterImpl.SID + " saw " + text);
		synchronized (this.told) {
			for (String each : this.told) {
				lines.add(ClusterImpl.SID + " was told " + each);
			}
		}
		return lines;
	}

	public void tell(String text) {
		this.told.add(text);
		if (text.equals(ClusterImpl.SID)) {
			throw new IllegalStateException("not me");
		}
	}

	public String ask(String text) {
		if (text.equals(ClusterImpl.SID)) {
			try {
				Thread.sleep(ClusterImpl.LATE);
			} catch (InterruptedException e) {
				Thread.currentThread().interrupt();
			}
		}
		return ClusterImpl.SID;
	}
}
