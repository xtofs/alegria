#!/usr/bin/env bash
# Packs Alegria into a local folder and builds a brand-new console project against that folder,
# the way a user of the NuGet package would. Nothing is published anywhere.
#
#   scripts/test-package.sh
#
# Leaves the package in artifacts/ and the test project in a temporary folder (printed at the end).
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
feed="$root/artifacts"
work="$(mktemp -d)"

rm -rf "$feed"
dotnet pack "$root/src/Alegria.Runtime" -c Release -o "$feed" --nologo -v q

version="$(basename "$feed"/Alegria.*.nupkg .nupkg)"
version="${version#Alegria.}"
echo "Packed Alegria $version"

# A new project that takes Alegria from the local folder (not from this repository's sources).
cat > "$work/nuget.config" <<XML
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <!-- Alegria comes from the local folder only; the .NET reference packs come from nuget.org. -->
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Alegria" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
  <config>
    <!-- A fresh package cache, so an older package of the same version is never reused. -->
    <add key="globalPackagesFolder" value="$work/packages" />
  </config>
</configuration>
XML

cat > "$work/Hello.csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <RollForward>Major</RollForward>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Alegria" Version="$version" />
  </ItemGroup>
</Project>
XML

cat > "$work/Grammar.cs" <<'CS'
using System.Text.RegularExpressions;
using Alegria;
using TokenAttribute = Alegria.TokenAttribute<Hello.SumToken>;
using static Hello.SumToken;

namespace Hello;

public enum SumToken : ushort
{
    [Literal("+")] Plus,
    [Pattern] Number,
    [Trivia] Whitespace,
    [EndOfInput] EndOfInput,
    [ErrorToken] Error,
}

[Lexer<SumToken>]
public partial class SumLexer
{
    [Token(Number)]     [GeneratedRegex(@"\G\d+")] private static partial Regex Num();
    [Token(Whitespace)] [GeneratedRegex(@"\G\s+")] private static partial Regex Space();
}

[Parser<SumLexer>]
public partial class SumParser : Grammar<SumToken>
{
    static Rule Sum => Define(() => Token(Number) + Many(Token(Plus) + Token(Number)) + EndOfInput);
}
CS

cat > "$work/Program.cs" <<'CS'
using System;
using Alegria;
using Hello;

var pipeline = SumParser.Pipeline("1 + 2 + ");
Console.WriteLine(pipeline.Tree.Root.ToFullString() == "1 + 2 + " ? "tree is lossless" : "BUG: tree lost text");
foreach (Diagnostic d in pipeline.Diagnostics)
{
    Console.WriteLine(pipeline.Format(d));
}
CS

echo "Building and running a new project from the package ..."
(cd "$work" && dotnet run --nologo -v q)
echo
echo "OK. Test project: $work"
