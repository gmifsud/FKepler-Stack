package oracle;

import java.io.Serializable;
import java.math.BigDecimal;
import java.util.ArrayList;
import java.util.Date;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/**
 * A bean that covers the common field types.
 */
public class Order implements Serializable {

	private static final long serialVersionUID = 1L;

	public enum State {
		NEW, PAID
	}

	private long id;

	private BigDecimal total;

	private State state;

	private Date when;

	private List<String> lines = new ArrayList<String>();

	private Map<String, Integer> qty = new HashMap<String, Integer>();

	public static Order sample() {
		Order order = new Order();
		order.id = 42L;
		order.total = new BigDecimal("19.90");
		order.state = State.PAID;
		order.when = new Date(1766448000000L);
		order.lines.add("a");
		order.lines.add("b");
		order.qty.put("a", 2);
		return order;
	}

	// Java's generic calls fill a bean through its setters
	public void setId(long id) {
		this.id = id;
	}

	public void setTotal(BigDecimal total) {
		this.total = total;
	}

	public void setState(State state) {
		this.state = state;
	}

	public void setWhen(Date when) {
		this.when = when;
	}

	public void setQty(Map<String, Integer> qty) {
		this.qty = qty;
	}

	public void setLines(List<String> lines) {
		this.lines = lines;
	}

	/** The canonical text that expected.tsv compares. */
	public String toString() {
		return this.id + "|" + this.total + "|" + this.state + "|" + this.when.getTime() + "|" + this.lines + "|" + this.qty;
	}
}
