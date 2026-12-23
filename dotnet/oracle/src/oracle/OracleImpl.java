package oracle;

import java.math.BigDecimal;
import java.math.BigInteger;
import java.sql.SQLException;
import java.time.LocalDateTime;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Date;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.kepler.annotation.Autowired;

@Autowired
public class OracleImpl implements OracleService {

	public static class CustomException extends RuntimeException {

		private static final long serialVersionUID = 1L;

		public CustomException(String message) {
			super(message);
		}
	}

	public String text(String value) {
		return value;
	}

	public int add(int a, int b) {
		return a + b;
	}

	public long pLong(long value) {
		return value;
	}

	public double pDouble(double value) {
		return value;
	}

	public boolean pBoolean(boolean value) {
		return value;
	}

	public byte pByte(byte value) {
		return value;
	}

	public short pShort(short value) {
		return value;
	}

	public float pFloat(float value) {
		return value;
	}

	public char pChar(char value) {
		return value;
	}

	public Byte bByte(Byte value) {
		return value;
	}

	public Short bShort(Short value) {
		return value;
	}

	public Float bFloat(Float value) {
		return value;
	}

	public Character bChar(Character value) {
		return value;
	}

	public byte[] bytes(byte[] value) {
		return value;
	}

	public BigDecimal bigDecimal(BigDecimal value) {
		return value;
	}

	public BigInteger bigInteger(BigInteger value) {
		return value;
	}

	public Date date(Date value) {
		return value;
	}

	public LocalDateTime localDateTime(LocalDateTime value) {
		return value;
	}

	public Order.State state(Order.State value) {
		return value;
	}

	public String[] array(String[] value) {
		return value;
	}

	public List<String> list(List<String> value) {
		return value;
	}

	public Set<String> set(Set<String> value) {
		return value;
	}

	public Map<String, Integer> map(Map<String, Integer> value) {
		return value;
	}

	public Order shared(Order first, Order second) {
		first.setLines(new ArrayList<String>(Arrays.asList(first == second ? "same" : "different")));
		return first;
	}

	public Order order(Order value, List<String> tags) {
		value.setLines(new ArrayList<String>(tags));
		return value;
	}

	public String over(String value) {
		return "string:" + value;
	}

	public String over(Integer value) {
		return "integer:" + value;
	}

	public void nothing() {
	}

	public String nullResult() {
		return null;
	}

	public String undeclaredJdk(String message) {
		throw new IllegalStateException(message);
	}

	public String undeclaredCustom(String message) {
		throw new CustomException(message);
	}

	public String declared(String message) throws OrderException {
		throw new OrderException(message);
	}

	public String declaredWithCause(String message) throws OrderException {
		OrderException exception = new OrderException(message);
		exception.initCause(new SQLException("db"));
		throw exception;
	}

	public String generic(String a, int b) {
		return a + b;
	}

	public Order genericSample() {
		return Order.sample();
	}

	public String slow(int milliseconds) throws InterruptedException {
		Thread.sleep(milliseconds);
		return "slept";
	}
}
