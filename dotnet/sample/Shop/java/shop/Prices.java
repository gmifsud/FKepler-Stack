package shop;

import java.math.BigDecimal;

import com.kepler.annotation.Service;

@Service
public interface Prices {

	BigDecimal quote(String article);

	/** The same. The caller asks several instances at once, which is its own affair. */
	BigDecimal quoteFastest(String article);
}
