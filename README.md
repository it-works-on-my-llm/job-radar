# Job Radar

A fast, private desktop app that finds new job postings early and helps you pick the ones worth applying to.

Status: early development. There's nothing to download yet; downloads start with the first release.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/postings-dark.png">
  <img src="docs/images/postings-light.png" alt="Job Radar's Postings tab: a list of postings with their scores, and one posting's score explained beside it">
</picture>

## What it does

- Reads the company job boards you add, on Greenhouse, Lever and Ashby. New postings often show up there first.
- Lets you say what you're looking for. Postings that don't fit are left out, and you can see the reason.
- Gives every posting a score from 0 to 100 and shows how it got there. You can change the rules behind it.
- Shows the postings that reach your threshold in the Curated view, best first. All shows the rest too.
- Runs only while it's open. Nothing keeps going in the background.
- Has no telemetry. Your data stays on your computer.
- Runs on Windows and Linux. macOS downloads are added when a build is ready.

LinkedIn, Indeed and more job board systems are planned.

## Get started

New to Job Radar? [Using Job Radar](docs/using.md) shows how to add your first board, say what you're looking for and sort through postings.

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
- Place names, abbreviations and level words (facts, project-authored lists): the states, provinces and countries, the short forms such as "RN" and the words such as "senior" that Job Radar knows when it compares a posting with your profile.

## License

Job Radar is released under the [MIT License](LICENSE).
