package shop;

import java.math.BigDecimal;

import com.kepler.annotation.Service;

@Service
public interface Payments {

	/** Takes the amount once, however often it is called with the same id. Refuses an id that was paid back. */
	void pay(String id, BigDecimal amount);

	/** Gives back what was taken for the id, if anything was. Can be repeated. */
	void refund(String id);

	/** What was taken and not given back. */
	BigDecimal taken();
}
