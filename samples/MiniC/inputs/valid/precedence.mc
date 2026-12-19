fn ops() -> bool {
    let a = 1 + 2 * 3 - 4 / 2 % 3;
    let b = -a * -(a + 1);
    a = b = 3;
    return a <= b || a >= b && !(a != b) == true;
}
