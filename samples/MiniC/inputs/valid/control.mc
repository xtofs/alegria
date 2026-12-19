fn fib(n: int) -> int {
    if (n < 2) {
        return n;
    } else if (n == 2) {
        return 1;
    } else {
        return fib(n - 1) + fib(n - 2);
    }
}

fn count(limit: int) {
    let i = 0;
    while (i < limit && !done(i)) {
        i = i + 1;
        {
            log(i % 3);
        }
    }
    return;
}
