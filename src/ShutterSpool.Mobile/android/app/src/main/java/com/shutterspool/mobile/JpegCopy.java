package com.shutterspool.mobile;

import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.OutputStream;

final class JpegCopy {
    static final long MAXIMUM = 512L * 1024 * 1024;

    private JpegCopy() {}

    static void write(File file, OutputStream destination, long expected, Runnable check) throws IOException {
        try (destination; var input = new FileInputStream(file)) {
            if (expected <= 0 || expected > MAXIMUM || file.length() != expected) {
                throw new IOException("Incomplete JPEG staging");
            }
            byte[] buffer = new byte[64 * 1024];
            long total = 0;
            int count;
            while ((count = input.read(buffer)) != -1) {
                check.run();
                total += count;
                if (total > expected) throw new IOException("JPEG exceeds declared size");
                destination.write(buffer, 0, count);
            }
            if (total != expected) throw new IOException("Incomplete JPEG staging");
            destination.flush();
        }
    }
}
