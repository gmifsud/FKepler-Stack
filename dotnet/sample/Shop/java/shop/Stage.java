package shop;

import com.kepler.annotation.Service;

/**
 * Lets the demo direct one instance. Every instance has it.
 */
@Service
public interface Stage {

	/** From now on, each call for the shop takes at least so long. */
	void slow(int millis);

	/** How many calls for the shop are running now. */
	int busy();
}
