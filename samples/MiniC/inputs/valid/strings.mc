let greeting: string = "hi";

fn describe(name: string, age: int) -> string {
    return "${name} is ${age + 1 - 1} years old\n";
}

fn nested() -> string {
    return "outer ${ "inner ${1 + 2}" } \"quoted\" $5";
}
