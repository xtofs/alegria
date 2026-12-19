struct Point {
    x: int;
    y: int;
}

/* Distance squared between two points. */
fn dist2(a: Point, b: Point) -> int {
    let dx = a.x - b.x;
    let dy: int = a.y - b.y;
    return dx * dx + dy * dy;
}
