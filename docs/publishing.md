# Publishing the Alegria package

This is a checklist for putting the NuGet package `Alegria` on nuget.org for the first time. It
assumes you have not done this before. **Nothing in the repository publishes by itself**: the
publish happens only when you push a tag that starts with `v` (step 6). Steps 1 and 2 publish
nothing and can be repeated as often as you like.

Where things are:

| Thing | Where |
| --- | --- |
| The package definition (name, description, what goes in it) | `src/Alegria.Runtime/Alegria.Runtime.csproj` |
| The version | The git tag (read by MinVer, configured in `src/Alegria.Runtime/Alegria.Runtime.csproj`) |
| Build and test on every push | `.github/workflows/ci.yml` |
| Publish when a tag is pushed | `.github/workflows/release.yml` |
| Local test of the package | `scripts/test-package.sh` |

## Versions

**The version of the package is the git tag.** There is no version number in any file to edit: the tool
MinVer reads the newest tag that starts with `v`. The tag `v0.2.0` makes package version `0.2.0`, and
`v0.2.0-preview.1` makes `0.2.0-preview.1`. The `release.yml` workflow refuses to publish if the two ever
disagree.

The first package is **`0.1.0-preview.1`**. Two things say "unstable" to NuGet users: the `0.` and a
`-preview` suffix. Because of the suffix, nuget.org hides the package from people who do not tick
*Include prerelease*, and `dotnet add package Alegria` does not pick it unless you pass `--prerelease`.
That is what you want while the API can still change.

| To release | Git tag | Package version |
| --- | --- | --- |
| A preview | `v0.2.0-preview.1`, then `v0.2.0-preview.2`, ... | the same without the `v` |
| A stable version | `v0.2.0` | `0.2.0` |
| A bug fix of that version | `v0.2.1` | `0.2.1` |

A build between tags (your own `dotnet pack`, or CI) gets a version like `0.2.0-preview.0.5`: the tag's
version plus the number of commits since. It is only ever published when you push a tag.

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

## 4. Create the nuget.org account

1. Sign in at https://www.nuget.org with a Microsoft account (or create one). Verify your email.
2. Note your **profile name**: click your name at the top right; it is the name in the address of your
   profile page (`nuget.org/profiles/NAME`). It is **not** your email address. You need it in step 5.

## 5. Let GitHub publish without a stored key (Trusted Publishing)

nuget.org recommends *Trusted Publishing* over API keys, and the release workflow uses it. A long-lived API key is
a password that sits in GitHub and can leak. With Trusted Publishing you tell nuget.org once "the
workflow `release.yml` in my repository `alegria` may publish my packages". When the workflow runs,
GitHub vouches for it, and nuget.org hands the workflow an API key that **expires after one hour**.
There is nothing secret to store except your profile name.

1. On nuget.org click your name, then **Trusted Publishing**, then add a policy:
   - **Repository Owner**: your GitHub user name (or organization).
   - **Repository**: `alegria`
   - **Workflow File**: `release.yml` (the file name only, not the folder)
   - **Environment**: leave empty.
   - **Package owner**: you.
   - **Scopes**: allow publishing *new packages* and *new versions*, with the glob pattern `Alegria*`.
2. In your GitHub repository: **Settings**, **Secrets and variables**, **Actions**,
   **New repository secret**. Name `NUGET_USER`, value your nuget.org profile name from step 4. (It is not
   really secret; the workflow only reads it from there.)

Notes:
- A policy for a **private** repository is active for 7 days and becomes permanent after the first
  successful login of the workflow. For a public repository this does not matter.
- The workflow already has the permission this needs (`id-token: write`); you change nothing in it.

### If the first publish is refused

The nuget.org documentation does not say outright whether the very first version of a brand-new
package id can be pushed through Trusted Publishing. The policy scope "new packages" in step 1 is
meant for that, so try it first. If the `Release` workflow fails at the push step with a message that
you are not allowed to create the package (the login step itself succeeded), use a one-time API key
for just the first version:

1. On nuget.org: your name, **API Keys**, **Create**. Key name `alegria-first-push`; scope *Push
   new packages and package versions*; glob pattern `Alegria*`; **Expires In: 1 day**.
2. Copy the key (it is shown once) and push the package from your machine, not from GitHub:

   ```bash
   scripts/test-package.sh
   ```

   ```bash
   dotnet nuget push artifacts/Alegria.0.1.0-preview.1.nupkg --api-key PASTE_KEY_HERE --source https://api.nuget.org/v3/index.json
   ```

3. That version now exists, so do not tag it again. Use `preview.2` for the first workflow publish.
4. **Delete the key right afterwards** (API Keys page, **Delete**), and never paste it into a file or
   chat. From the second version on, Trusted Publishing does everything.

## 6. Publish

Check that everything you want in the release is committed, pushed, and green on GitHub (Actions tab).
Then tag the commit and push the tag:

```bash
git tag v0.1.0-preview.1
```

```bash
git push origin v0.1.0-preview.1
```

That starts the `Release` workflow (Actions tab), which does this in order:

1. **Test**: builds, runs all tests, and builds a fresh project from the package. If anything fails,
   the workflow stops here and nothing is published.
2. **Publish**: packs the package, checks that its version equals the tag, asks nuget.org for a
   temporary key (Trusted Publishing), pushes the package, and creates a **GitHub Release** with
   generated notes (the pull requests and commits since the last release) and the `.nupkg` attached.
   A tag with a `-` in it, like `v0.1.0-preview.1`, is marked "pre-release" there.

If it is green, the package appears on https://www.nuget.org/packages/Alegria after a few minutes (it is
validated first; you get an email). Search results can take up to an hour.

If the workflow fails **before** the push step, fix the problem, commit and push the fix, then move the tag
to the new commit (`git tag -d v0.1.0-preview.1`, `git push origin :refs/tags/v0.1.0-preview.1`, tag again,
push the tag). If the push step itself succeeded, that version exists for good: use the next number
(`v0.1.0-preview.2`).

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

Once the first release has worked, this is the whole routine:

1. Merge or push your changes to `main`, and wait until the **CI** run on GitHub is green.
2. Pick the next version (see the table under *Versions*): a preview such as `v0.2.0-preview.1` while you
   are still trying things out, or a stable one such as `v0.2.0`.
3. Tag and push:

   ```bash
   git tag v0.2.0
   ```

   ```bash
   git push origin v0.2.0
   ```

4. Watch the **Release** run in the Actions tab. When it is green, the new version is on nuget.org and on
   the repository's **Releases** page, with notes generated for you.
5. Optional: edit the GitHub Release to add a sentence for people, such as what to try.

There is nothing else to edit, no key to renew (the policy from step 5 stays in place) and no version
number in a file. To release something that is not ready for everyone, use a preview tag: people
only get it if they ask for prereleases.

If you only want to see what a release would produce, run `scripts/test-package.sh` first.
