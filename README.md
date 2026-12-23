# Job Radar

A fast, private desktop app that finds new job postings early and shows only the ones worth applying to.

Status: early development. There's nothing to download yet; downloads start with the first release.

## What it does

- Checks company career boards first, where new postings appear soonest, plus LinkedIn and Indeed without signing in.
- Gives every posting a 0-100 score that explains itself, and you can tune the rules behind it.
- Runs only while it's open. Nothing keeps going in the background.
- Has no telemetry. Your data stays on your computer.
- Works on Windows, macOS and Linux.

## Install

See [Installing Job Radar](docs/install.md): which file to download for your computer, what to do about the warnings Windows and macOS show for an unsigned app, where your data is kept, and how to check a download.

## Roadmap

See what's done, what's in progress and what's planned on the [public roadmap](https://github.com/users/it-works-on-my-llm/projects/2/views/1).

## Data sources

Job Radar reads job postings from the board systems below, and ships data tables written for the project from public facts. Postings belong to the companies and boards that publish them. Third-party components are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

- Job postings from Ashby job boards
- Job postings from Greenhouse job boards
- Job postings from Lever job boards
- ISO 4217 minor units (facts, project-authored list): how many decimal digits each currency's minor unit has, checked against the list the ISO 4217 maintenance agency publishes.

## License

Job Radar is released under the [MIT License](LICENSE).
