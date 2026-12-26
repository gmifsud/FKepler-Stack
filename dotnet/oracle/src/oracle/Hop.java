package oracle;

import com.kepler.annotation.Service;

/**
 * One node of a chain. Version 1 is the first after the caller, and calls version 2, which is the last.
 */
@Service(version = "1")
public interface Hop {

	/** Adds a line with the trace headers that this node has received, and passes the text on. */
	String pass(String seen);
}
