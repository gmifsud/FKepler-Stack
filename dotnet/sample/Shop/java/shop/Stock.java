package shop;

import com.kepler.annotation.Service;

@Service
public interface Stock {

	StockLevel level(String article);
}
