package com.kepler.com.caucho.hessian.io;

import java.io.IOException;

/**
 * Kepler addition: ThrowableSerializer without reflective access, for JDK 16+. The field order, and so the wire format, is the same
 */
public class UnsafeThrowableSerializer extends UnsafeSerializer {
  public UnsafeThrowableSerializer(Class<?> cl)
  {
    super(cl);
  }

  @Override
  public void writeObject(Object obj, AbstractHessianOutput out)
    throws IOException
  {
    // Fills the stackTrace field, which the JVM populates lazily
    ((Throwable) obj).getStackTrace();

    super.writeObject(obj, out);
  }
}
