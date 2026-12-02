package com.dtronix.nexnet.interop.host;

import java.util.concurrent.CompletableFuture;

/** A detached invocation ({@code invoke} or {@code tryInvoke} with {@code detach}). */
final class FutureEntry {
    final CompletableFuture<Object> future;
    /** A {@code tryInvoke} future: its value is the try result object (§6.5.1), not a typed-JSON result. */
    final boolean tryResult;

    FutureEntry(CompletableFuture<Object> future) {
        this(future, false);
    }

    FutureEntry(CompletableFuture<Object> future, boolean tryResult) {
        this.future = future;
        this.tryResult = tryResult;
    }
}
