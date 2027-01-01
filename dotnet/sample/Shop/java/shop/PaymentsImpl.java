package shop;

import java.math.BigDecimal;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Set;

import com.kepler.annotation.Autowired;

@Autowired
public class PaymentsImpl implements Payments {

	private final Map<String, BigDecimal> taken = new HashMap<String, BigDecimal>();

	/** A payment can arrive after it was given back, if it was under way for long. */
	private final Set<String> refunded = new HashSet<String>();

	public synchronized void pay(String id, BigDecimal amount) {
		if (this.refunded.contains(id)) {
			throw new IllegalStateException("This payment was given back");
		}
		this.taken.put(id, amount);
	}

	public synchronized void refund(String id) {
		this.refunded.add(id);
		this.taken.remove(id);
	}

	public synchronized BigDecimal taken() {
		BigDecimal sum = new BigDecimal("0.00");
		for (BigDecimal each : this.taken.values()) {
			sum = sum.add(each);
		}
		return sum;
	}
}
