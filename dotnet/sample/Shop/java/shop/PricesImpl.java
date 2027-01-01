package shop;

import java.math.BigDecimal;

import com.kepler.annotation.Autowired;

@Autowired
public class PricesImpl implements Prices {

	public BigDecimal quote(String article) {
		StageImpl.work();
		return BigDecimal.valueOf(600 * article.length(), 2);
	}

	public BigDecimal quoteFastest(String article) {
		return this.quote(article);
	}
}
