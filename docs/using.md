# Using Job Radar

This guide covers everyday use: adding job boards, saying what you're looking for, and sorting through
postings. To install Job Radar, see [Installing Job Radar](install.md).

## Get started

1. **Add a board**, so there are postings to look at. [Add your first board](#add-your-first-board)
   shows how.
2. **Set up your profile.** Open the **Profile** tab, type the job titles you want, one per line, and
   press **Save**. [Say what you're looking for](#say-what-youre-looking-for) explains the other
   fields.
3. **Read Curated.** On the **Postings** tab, choose **Curated** to see the postings that fit you, best
   first.

## Add your first board

Job Radar reads the job boards companies run on **Greenhouse**, **Lever** and **Ashby**. You choose
which companies to follow.

1. Go to a company's careers page and open the page that **lists all its jobs**, not the page for one
   job.
2. Look at the address in your browser. It works if it looks like one of these, where `example-co`
   stands for the company:

   | Board system | Address |
   |---|---|
   | Greenhouse | `https://boards.greenhouse.io/example-co` or `https://job-boards.greenhouse.io/example-co` |
   | Lever | `https://jobs.lever.co/example-co` or `https://jobs.eu.lever.co/example-co` |
   | Ashby | `https://jobs.ashbyhq.com/example-co` |

3. In Job Radar, open the **Sources** tab, paste the address and press **Add**.

Job Radar fetches the new board right away, and its postings appear on the **Postings** tab.

Some companies show their jobs on their own website, and that address won't work. If a job or its
"Apply" button takes you to an address that starts like one of those above, keep only the part up to
the company's name and paste that.

If you only know the board's key, the `example-co` part, type that instead and choose the board type
next to it.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/sources-dark.png">
  <img src="images/sources-light.png" alt="The Sources tab with three boards, each with its last run, an on/off switch and a Fetch now button">
</picture>

## Say what you're looking for

The **Profile** tab decides which postings are Curated. Everything on it is optional, and an empty
field means anything is fine.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="images/profile-dark.png">
  <img src="images/profile-light.png" alt="The Profile tab with three job titles, how many postings fit each one, and buttons that add other titles">
</picture>

| Field | What it does |
|---|---|
| Job titles | Leaves out every other kind of job. A title that fits scores higher than one that's only related. |
| Titles to avoid | Leaves out postings with these words in the title. |
| Level | Leaves out postings below your range, and those more than one step above it. |
| Work mode | Leaves out postings that work in a way you didn't tick. |
| Places | Leaves out hybrid and on-site jobs that are somewhere else. A city, a state or a country works. |
| Least pay | Gives jobs that pay less a lower score. It never leaves one out. |

**One step above** your range still shows, with a lower score, because it may be worth a try. If your
range ends at mid level, you still see senior jobs, but not lead ones.

Press **Save** when you're done. Job Radar scores every posting again and says how many are Curated.

### Check your titles

Companies use many names for the same job. **Check titles** shows how many of your postings fit each
title you typed. A related posting is in the same field, but in another role, such as "Revenue
Operations Specialist" for "Revenue Operations Analyst".

Under **Also in your postings** are other names that jobs like yours go by. Press one to add it to your
titles. Nothing changes until you press **Save**.

### Two examples

| | Starting out | Senior |
|---|---|---|
| Job titles | Registered Nurse, Staff Nurse, Graduate Nurse | Marketing Director, Head of Marketing, VP Marketing |
| Titles to avoid | Travel | Assistant |
| Level | From "Intern or trainee" to "Entry level or junior" | From "Principal, head or director" to "Vice president" |
| Work mode | On-site | Remote, Hybrid |
| Places | Columbus, OH | Chicago, IL |
| Least pay | 30 USD per hour | 150,000 USD per year |

### When a posting doesn't say

Many postings leave out the pay, the level or the work mode. The details then read "the posting doesn't
say". A posting is never left out for that. It gets a middle score for that part, so you can check for
yourself.

### If Curated shows too little or too much

Too little:

- Press **Check titles** and add the names that fit.
- Widen the level range, or tick another work mode.
- Remove a place or a title to avoid.
- Open **All** and select a posting marked **Excluded** to see why it was left out.

Too much:

- Use longer titles: "Marketing Analyst" instead of "Analyst".
- Add words you keep seeing to **Titles to avoid**.
- Narrow the level range.
- [Raise the threshold](#change-the-threshold).

### What it can't do yet

- **Remote jobs in another country.** A remote job is never left out for its place, even when it's only
  open to people somewhere else. Check the posting before you apply.
- **A level for each title.** One range counts for all your titles.
- **Other languages.** Titles in other languages are compared word by word, but short forms and level
  words are only known in English, so they fit less well.

## When boards are checked

Each board is checked about every 15 minutes, but only while Job Radar is open. After you start it,
the first checks are spread over about 15 minutes. **Fetch now** checks a board right away, and its
switch turns it off and on.

Each board shows how its last check went:

| Message | What it means |
|---|---|
| Not fetched yet | The board hasn't been checked so far. |
| Fetched 12 min ago · 34 postings | It worked, and the board listed 34 postings. |
| No changes since the last fetch | It worked, and nothing on the board had changed. |
| Failed: … | The board couldn't be read, for the reason given. "The board wasn't found" usually means the address is wrong or the company moved its board. For other reasons, wait for the next check. |
| Stopped early: … | Only part of the list was read, for the reason given. |

When a check brings in new postings that reach your threshold, a message at the top of the window
says how many. **Show** opens them.

## Sort through postings

The Postings tab has two views:

- **All** lists every posting, newest first.
- **Curated** lists the ones that score at or above your threshold, best first.

Select a posting to see its details, how it got its score, and its description. **Open original**
opens the posting's page in your browser, after showing you the address.

Every posting has a state:

- **New:** you haven't opened it yet.
- **Seen:** you've opened it.
- **Saved:** you pressed **Save**. Saved postings are kept until you unsave them.
- **Dismissed:** you pressed **Dismiss**. It's hidden from both views.

To bring a dismissed posting back, open **All**, turn on **Show dismissed**, select the posting and
press **Bring back**.

### Keys

| Key | What it does |
|---|---|
| Up and Down | Move through the list |
| S | Save the selected posting, or unsave it |
| D | Dismiss the selected posting, or bring it back |
| Ctrl+F | Go to the search box |
| Esc | Go from the search box back to the list |
| Ctrl+1 | Show All |
| Ctrl+2 | Show Curated |
| Ctrl+Tab | Go to the next tab |
| Ctrl+Shift+Tab | Go to the previous tab |

S and D work while the list is focused. On a Mac, use Control for these keys, not Command.

## How scores work

Job Radar's starting rules compare each posting with
[your profile](#say-what-youre-looking-for). First they leave out
postings that don't fit: another kind of job, a title to avoid, a level below yours or more than one
step above it, or a work mode or place you don't want. A posting that doesn't mention one of these is
never left out for it.

The rest get a score, the sum of six parts, up to 100 points:

| Part | Points | What it looks at |
|---|---|---|
| `title` | up to 30 | How well its title fits a job you want: 30 when it's the same job, 15 when it's a related one. The order of the words, plurals and common short forms such as "RN" don't matter. |
| `level` | up to 20 | 20 for a level you want, 6 for one step above it. |
| `fresh` | up to 15 | How new the posting is. It gets all 15 for the first 6 hours, then loses half of what's left every two days. |
| `mode` | up to 15 | 15 when it's remote, hybrid or on-site as you want. |
| `pay` | up to 12 | How the middle of its pay range compares with the least you want: 8.4 when it's the same, all 12 from 20% above it, and 0 from 20% below it. |
| `benefits` | up to 8 | How often it mentions pay ranges and benefits, such as "health insurance" or "parental leave". Two mentions get 4 points, and more get closer to 8. |

If a posting doesn't give a detail, that part gets a middle value instead of zero: 12 for `level`, 9
for `mode` and 6 for `pay`. Pay in another currency also gets 6. If it doesn't give its date, Job
Radar counts from when it first found it. A posting that mentions no benefits gets 0 for `benefits`.

An empty field in your profile gives every posting all the points for its part. With nothing filled in,
every posting scores at least 77, so it's in Curated.

### Change the threshold

The threshold is the score a posting needs to be Curated. It starts at 60. If Curated shows too much,
raise it; if it shows too little, lower it. Go to **Settings**, change **Curated
threshold** and press **Save**.

### Change the rules

The rules are text in a format called JSON, under **Rules** in Settings. Here's a small change to
start with: leaving out a company you're not interested in.

1. Find this line:

   ```
   "knockouts": [
   ```

2. Replace it with this, using the company's name as it appears on its postings:

   ```json
   "knockouts": [
     {
       "type": "companyList",
       "id": "not-for-me",
       "companies": ["Example Co"],
       "reason": "Not a company I want to work for"
     },
   ```

3. Press **Save rules**.

Job Radar checks the rules before it saves them. If something's wrong, it lists what to fix and keeps
your old rules running. Once saved, every posting is scored again. In this example, Example Co's
postings get a score of 0, show **Excluded** in All and never appear in Curated.

You can also change how much each part counts, by changing its `maxPoints`. The six numbers must
still add up to 100.

**To get the original rules back**, press **Load starter rules** and then **Save rules**.

## How long postings are kept

Postings are deleted 7 days after Job Radar first found them, to keep the list short. Saved ones stay.
A deleted posting doesn't come back as new just because the company still lists it.

To keep postings longer or shorter, change **Days to keep** in Settings, from 1 to 90.

Your postings and settings are on your computer only.
[Where Job Radar keeps your data](install.md#where-job-radar-keeps-your-data) shows the folder.
