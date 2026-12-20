package com.kepler.admin.status;

import java.util.Map;

import com.kepler.annotation.Async;
import com.kepler.annotation.Internal;
import com.kepler.annotation.Service;
import com.kepler.host.Host;

/**
 * @author kim 2015-08-08
 */
@Service(version = "0.0.8")
@Internal
public interface Feeder {

	/**
	 * @param timestmap send time
	 * @param local host
	 * @param status status map
	 */
	@Async
	public void feed(long timestamp, Host local, Map<String, Point> status);
}
