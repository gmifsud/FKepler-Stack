package oracle;

import java.util.List;

import com.kepler.annotation.Service;

/**
 * For calls that go to several nodes at once. Each node says who it is.
 */
@Service(version = "1")
public interface Cluster {

	/** One line with the sid of the node and the text, and one for each text that it has been told. */
	List<String> seen(String text);

	/** Fails on the node whose sid is the text. */
	void tell(String text);

	/** The sid of the node. Late, if it is the text. */
	String ask(String text);
}
