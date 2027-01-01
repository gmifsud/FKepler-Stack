package shop;

import java.io.Serializable;

/**
 * The next version of the class, for scene 5: it has one more field, which the contract of the shop lacks.
 */
public class StockLevel implements Serializable {

	private static final long serialVersionUID = 1L;

	private String article;

	private int available;

	private int reserved;

	public StockLevel() {
	}

	public StockLevel(String article, int available) {
		this.article = article;
		this.available = available;
		this.reserved = 1;
	}

	public String getArticle() {
		return this.article;
	}

	public int getAvailable() {
		return this.available;
	}

	public int getReserved() {
		return this.reserved;
	}
}
