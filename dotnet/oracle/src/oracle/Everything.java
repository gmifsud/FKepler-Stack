package oracle;

import java.io.Serializable;
import java.math.BigDecimal;
import java.math.BigInteger;
import java.time.LocalDateTime;
import java.util.Date;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * A bean with a field of every type that both stacks support. The codec test sends random ones through Java and back.
 */
public class Everything implements Serializable {

	private static final long serialVersionUID = 1L;

	boolean pBoolean;

	byte pByte;

	short pShort;

	int pInt;

	long pLong;

	float pFloat;

	double pDouble;

	char pChar;

	Boolean bBoolean;

	Byte bByte;

	Short bShort;

	Integer bInt;

	Long bLong;

	Float bFloat;

	Double bDouble;

	Character bChar;

	String text;

	byte[] bytes;

	BigDecimal decimal;

	BigInteger big;

	Date instant;

	LocalDateTime local;

	Order.State state;

	int[] ints;

	short[] shorts;

	float[] floats;

	String[] texts;

	Date[] dates;

	Short[] boxedShorts;

	Float[] boxedFloats;

	Object[] objects;

	byte[][] blobs;

	int[][] grid;

	Order.State[] states;

	List<Long> longs;

	List<Short> smalls;

	List<Float> reals;

	List<BigDecimal> decimals;

	Set<String> names;

	Map<String, Integer> counts;

	Map<Long, List<Order>> orders;

	Order order;

	Object anything;

	Everything next;
}
