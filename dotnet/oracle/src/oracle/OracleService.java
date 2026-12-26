package oracle;

import java.math.BigDecimal;
import java.math.BigInteger;
import java.time.LocalDateTime;
import java.util.Date;
import java.util.List;
import java.util.Map;
import java.util.Set;

import com.kepler.annotation.Generic;
import com.kepler.annotation.Service;

/**
 * The contract both stacks implement. Each method isolates one wire behaviour; expected.tsv holds the result of each.
 */
@Service(version = "1.2.3", catalog = "cat")
public interface OracleService {

	String text(String value);

	int add(int a, int b);

	long pLong(long value);

	double pDouble(double value);

	boolean pBoolean(boolean value);

	byte pByte(byte value);

	short pShort(short value);

	float pFloat(float value);

	char pChar(char value);

	Byte bByte(Byte value);

	Short bShort(Short value);

	Float bFloat(Float value);

	Character bChar(Character value);

	byte[] bytes(byte[] value);

	BigDecimal bigDecimal(BigDecimal value);

	BigInteger bigInteger(BigInteger value);

	Date date(Date value);

	LocalDateTime localDateTime(LocalDateTime value);

	Order.State state(Order.State value);

	String[] array(String[] value);

	List<String> list(List<String> value);

	Set<String> set(Set<String> value);

	Map<String, Integer> map(Map<String, Integer> value);

	/** Returns the order, with "same" or "different" as its only line: whether both arguments arrived as one object. */
	Order shared(Order first, Order second);

	Order order(Order value, List<String> tags);

	/** Overloads: the argument type selects the method. */
	String over(String value);

	String over(Integer value);

	void nothing();

	String nullResult();

	String undeclaredJdk(String message);

	String undeclaredCustom(String message);

	String declared(String message) throws OrderException;

	String declaredWithCause(String message) throws OrderException;

	@Generic
	String generic(String a, int b);

	/** For a caller that has no class for the result. */
	@Generic
	Order genericSample();

	/** Holds the call open, for drain and connection-loss tests. */
	String slow(int milliseconds) throws InterruptedException;
}
