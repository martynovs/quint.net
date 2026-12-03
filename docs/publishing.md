# Publishing Quint.Net

Normal [CI](../.github/workflows/ci.yml) builds a package without publishing it. The [Publish NuGet workflow](../.github/workflows/publish-nuget.yml) is manual and only runs on `main`. Its default is a dry run: test, pack, and upload an artifact. Checking **Publish to public NuGet.org** pushes that exact artifact to NuGet.org.

## One-time setup

The package is dual-licensed under `MIT OR Apache-2.0`. The workflow refuses to publish without license metadata.

1. Sign in to [NuGet.org](https://www.nuget.org/) and open **Trusted Publishing** from your account menu. Create a GitHub policy using owner `martynovs`, repository `quint.net`, workflow filename `publish-nuget.yml`, and environment `nuget`. Restrict the package scope to `Quint.Net` and allow new packages for the first release. See [NuGet's Trusted Publishing guide](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing).
2. In the GitHub repository, open **Settings → Environments → nuget**. Add the environment variable `NUGET_USER` with your NuGet.org **profile name**, not your email address. No API key needs to be stored. Only deployments from `main` are permitted in this environment.

A Trusted Publishing policy for a private GitHub repository can initially be active for only seven days. Complete the first publish within that window, or renew the policy. NuGet.org packages are public even if their GitHub repository is private.

## Run a release

Check `VersionPrefix` in the project file. NuGet.org versions cannot be overwritten; bump the version before subsequent publishes.

```sh
gh workflow run publish-nuget.yml --ref main                  # dry run
gh workflow run publish-nuget.yml --ref main -f publish=true  # public release
```
