package shop;

import com.kepler.annotation.Autowired;

@Autowired
public class StockImpl implements Stock {

	public StockLevel level(String article) {
		StageImpl.work();
		return new StockLevel(article, 10 + article.length());
	}
}
