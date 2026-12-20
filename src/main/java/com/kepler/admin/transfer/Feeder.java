package com.kepler.admin.transfer;

import java.util.Collection;

import com.kepler.annotation.Async;
import com.kepler.annotation.Internal;
import com.kepler.annotation.Service;

/**
 * @author kim 2015-07-22
 */
@Service(version = "0.0.8")
@Internal
public interface Feeder {

	@Async
	public void feed(Collection<Transfers> transfer);
}
