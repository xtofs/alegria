# Publishing the Alegria package

This is a checklist for putting the NuGet package `Alegria` on nuget.org for the first time. It
assumes you have not done this before. **Nothing in the repository publishes by itself**: the
publish happens only when you push a tag that starts with `v` (step 6). Steps 1 and 2 publish
nothing and can be repeated as often as you like.

Where things are:

| Thing | Where |
| --- | --- |
| The package definition (name, description, what goes in it) | `src/Alegria.Runtime/Alegria.Runtime.csproj` |
| The version | `Directory.Build.props` (`VersionPrefix` and `VersionSuffix`) |
| Build and test on every push | `.github/workflows/ci.yml` |
| Publish when a tag is pushed | `.github/workflows/release.yml` |
| Local test of the package | `scripts/test-package.sh` |

## Versions

The first package is **`0.1.0-preview.1`**. Two things say "unstable" to NuGet users: the `0.` and the
`-preview` suffix. Because of the suffix, nuget.org hides the package from people who do not tick
*Include prerelease*, and `dotnet add package Alegria` does not pick it unless you pass `--prerelease`.
That is what you want while the API can still change.

| To release | `VersionPrefix` | `VersionSuffix` | Git tag |
| --- | --- | --- | --- |
| First preview | `0.1.0` | `preview.1` | `v0.1.0-preview.1` |
| Another preview | `0.1.0` | `preview.2` | `v0.1.0-preview.2` |
| 0.1.0 with no suffix | `0.1.0` | (empty) | `v0.1.0` |
| Next minor release | `0.2.0` | (empty) | `v0.2.0` |

A version can never be published twice, and nuget.org lets you *unlist* one but not delete it, so
check the package locally (step 1) before you tag.

## 1. Check the package on your machine (publishes nothing)

```bash
scripts/test-package.sh
```

This packs `Alegria` into `artifacts/` (which git ignores), then creates a brand-new console project
in a temporary folder that gets Alegria from that folder only, builds it, and runs it. It should end with
`tree is lossless` and a diagnostic, then `OK`. To look inside the package, rename
`artifacts/Alegria.*.nupkg` to `.zip` and open it: it holds `lib/net8.0/Alegria.Runtime.dll`,
`analyzers/dotnet/cs/Alegria.Generator.dll`, and the README.

To try the package in a project of your own, point that project at the folder with a `nuget.config`
next to its `.csproj`:

```xml
<configuration>
  <packageSources>
    <add key="alegria-local" value="/full/path/to/alegria/artifacts" />
  </packageSources>
</configuration>
```

and `dotnet add package Alegria --version 0.1.0-preview.1`.

## 2. Decide four things (once)

These go into `src/Alegria.Runtime/Alegria.Runtime.csproj` before you publish. The file has a comment where they belong.

1. **A license.** Without one, nobody may legally use the package. MIT is the common, permissive choice. If
   you pick it, add a `LICENSE` file to the repository root and, in the csproj,
   `<PackageLicenseExpression>MIT</PackageLicenseExpression>`. (The `NoWarn` for NU5125 can then go.)
2. **The repository URL**, after step 3: `<RepositoryUrl>https://github.com/YOU/alegria</RepositoryUrl>`.
   NuGet then shows a link to the source, and it fixes the relative links in the README.
3. **The author name** shown on nuget.org. It is `xtofs` now (the git user name). Change `<Authors>` if you want
   something else.
4. **The package id.** `Alegria` may already be taken on nuget.org. Search for it at
   https://www.nuget.org/packages?q=Alegria. If it is taken, change `<PackageId>` (for example
   `Alegria.Parsing`) and the name in `scripts/test-package.sh`, `release.yml` and the README.
   Ids are first come, first served, so decide before the first push.

## 3. Put the repository on GitHub

1. Create a GitHub account if you do not have one: https://github.com/signup.
2. Create an empty repository: https://github.com/new. Name it `alegria`; leave "Add a README",
   `.gitignore` and license **unticked** (they already exist here). Public is needed for free
   GitHub Actions minutes without limits and for the source link on nuget.org.
3. In your terminal, in the repository folder (this is the only time you add the remote):

   ```bash
   git remote add origin https://github.com/YOU/alegria.git
   ```

   ```bash
   git push -u origin main
   ```

   GitHub asks you to sign in. Use the GitHub CLI (`gh auth login`), or a personal access token as the
   password if you are asked for one.
4. Open the repository's **Actions** tab. The CI workflow starts by itself on that push. It builds,
   runs the tests, and runs `scripts/test-package.sh`. Wait for a green check. If it is red, open the
   run and read the failing step; the same commands run locally (`dotnet build Alegria.slnx`,
   `dotnet test --project tests/Alegria.Tests`).

## 4. Create the nuget.org account and an API key

1. Sign in at https://www.nuget.org with a Microsoft account (or create one). Verify your email.
2. Click your name, then **API Keys**, then **Create**.
3. Fill in:
   - **Key Name**: `alegria-github-actions`
   - **Select Scopes**: *Push new packages and package versions*
   - **Select Packages**, **Glob Pattern**: `Alegria*` (the first push of a new id needs a glob
     pattern, because the package does not exist yet)
   - **Expires In**: the default of 365 days is fine. Write the date down; a new key is needed after it.
4. Click **Create** and **copy the key now**. nuget.org shows it once.
5. Treat the key like a password: never put it in a file in the repository, in a chat, or in an issue.

## 5. Give the key to GitHub Actions

1. In your GitHub repository: **Settings**, **Secrets and variables**, **Actions**,
   **New repository secret**.
2. Name: `NUGET_API_KEY` (exactly this; `release.yml` uses it). Secret: paste the key. **Add secret**.

## 6. Publish

Check once more that `Directory.Build.props` has the version you want to publish and that everything
is pushed and green on GitHub. Then tag the commit and push the tag:

```bash
git tag v0.1.0-preview.1
```

```bash
git push origin v0.1.0-preview.1
```

That starts the `Release` workflow (Actions tab). It tests, packs, checks that the tag equals the
package version (so `v0.1.0-preview.1` only publishes a package named `0.1.0-preview.1`), and pushes
to nuget.org. If it is green, the package appears on https://www.nuget.org/packages/Alegria after a
few minutes (it is validated first; you get an email). Search results can take up to an hour.

If the workflow fails **before** the push step, fix the problem, move the tag
(`git tag -d v0.1.0-preview.1`, `git push origin :refs/tags/v0.1.0-preview.1`, tag again) and push it.
If the push step itself succeeded, that version exists for good: bump to `preview.2`.

## 7. Check the published package

In an empty folder:

```bash
dotnet new console -n Try
```

```bash
cd Try && dotnet add package Alegria --prerelease
```

Then add the grammar from the README's first-grammar section and `dotnet run`.

## Later releases

Change the version in `Directory.Build.props`, commit, push, wait for green CI, then tag and push the
tag as in step 6. The key from step 4 is reused until it expires.
