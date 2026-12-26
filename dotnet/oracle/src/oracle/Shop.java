package oracle;

import java.io.IOException;
import java.io.Serializable;
import java.sql.SQLException;
import java.util.ArrayList;
import java.util.Collection;
import java.util.List;
import java.util.Map;
import java.util.concurrent.Future;

import com.kepler.annotation.Service;

/**
 * Has what is hard to find in a contract, for ContractTextTests. Nobody serves it.
 */
@Service
public interface Shop extends ShopSearch<Shop.Order> {

	Page<Order> page(Labels labels, List<Customer>[] groups);

	/** A provider waits for it. */
	Future<List<Customer>> later();

	Future<Void> ping();

	default int size() {
		return 0;
	}

	static int ignored() {
		return 0;
	}

	class Page<T> implements Serializable {

		static final Object LOUD = Shop.loud();

		private List<T> items;

		private T first;

		private Item item;
	}

	interface Item {
	}

	class Ticket implements Item {

		private int seat;
	}

	class Labels extends ArrayList<String> {
	}

	abstract class Entity {

		private long id;

		protected String name;
	}

	class Order extends Entity {

		/** Hides that of Entity, but Hessian sends both. */
		private Integer name;

		private transient Object cache;

		private Kind kind;
	}

	/** Only a provider knows it, and what is in it. */
	class Special extends Order {

		private Gift gift;
	}

	class Gift {

		private char[] text;
	}

	class Customer {
	}

	class NotFound extends SQLException {

		private String key;
	}

	class Gone extends NotFound {
	}

	enum Kind implements Item {
		SMALL, LARGE {
			@Override
			public String toString() {
				return "large";
			}
		};

		static final Object LOUD = Shop.loud();
	}

	/** Nothing refers to it, and it is no part of the contract. */
	class Other {
	}

	Order ANONYMOUS = new Order() {
		private int extra;
	};

	static Object loud() {
		throw new IllegalStateException("The contract has run");
	}
}

class ShopPart {
}

/** Without the classes of Kepler, only its generic type is missing. */
class ShopRest extends ShopPart {

	private List<com.kepler.host.Host> hosts;
}

interface ShopSearch<T> {

	List<T> find(Map<String, ? extends Number> limits, Collection<?> any) throws IOException, Shop.NotFound;
}
