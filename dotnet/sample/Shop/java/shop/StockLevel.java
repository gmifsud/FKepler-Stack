package shop;

import java.io.Serializable;

public class StockLevel implements Serializable {

	private static final long serialVersionUID = 1L;

	private String article;

	private int available;

	public StockLevel() {
	}

	public StockLevel(String article, int available) {
		this.article = article;
		this.available = available;
	}

	public String getArticle() {
		return this.article;
	}

	public int getAvailable() {
		return this.available;
	}
}
