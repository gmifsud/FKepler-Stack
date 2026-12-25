package com.kepler.admin.status;

import java.io.Serializable;
import java.util.List;

/**
 * Time-point data
 * 
 * @author KimShen
 *
 */
public interface Point extends Serializable {

	/**
	 * Time points
	 * 
	 * @return
	 */
	public List<Long> times();

	/**
	 * Data set associated with the time points
	 * 
	 * @return
	 */
	public List<Long> datas();
}
