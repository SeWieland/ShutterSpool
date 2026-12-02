package com.shutterspool.mobile;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FilterOutputStream;
import java.io.IOException;
import java.nio.file.Files;
import java.util.Arrays;

public class JpegCopyCheck {
    public static void main(String[] args) throws Exception {
        File input = File.createTempFile("jpeg-export-check", ".jpg");
        try {
            byte[] staged = new byte[150_000];
            Arrays.fill(staged, (byte) 0xf3);
            Files.write(input.toPath(), staged);
            var received = new ByteArrayOutputStream();
            JpegCopy.write(input, received, staged.length, () -> {});
            if (!Arrays.equals(staged, received.toByteArray())) throw new AssertionError("Bytes changed");
            for (String failure : new String[]{"write", "flush", "close"}) {
                var out = new FilterOutputStream(new ByteArrayOutputStream()) {
                    @Override public void write(byte[] bytes, int start, int count) throws IOException {
                        if (count > 64 * 1024) throw new AssertionError("Unbounded copy");
                        if (failure.equals("write")) throw new IOException("write");
                        this.out.write(bytes, start, count);
                    }
                    @Override public void flush() throws IOException {
                        if (failure.equals("flush")) throw new IOException("flush");
                    }
                    @Override public void close() throws IOException {
                        if (failure.equals("close")) throw new IOException("close");
                        super.close();
                    }
                };
                try {
                    JpegCopy.write(input, out, staged.length, () -> {});
                    throw new AssertionError("Reported success after failed " + failure);
                } catch (IOException expected) {
                    if (!failure.equals(expected.getMessage())) throw expected;
                }
            }
        } finally {
            Files.delete(input.toPath());
        }
    }
}
