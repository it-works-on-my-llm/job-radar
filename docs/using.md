# Using Job Radar

This guide covers everyday use: adding job boards, sorting through postings, and making the scores
fit what you're looking for. To install Job Radar, see [Installing Job Radar](install.md).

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

A score is the sum of four parts, up to 100 points. Job Radar starts with these rules:

| Part | Points | What it looks at |
|---|---|---|
| `fresh` | up to 40 | How new the posting is. It gets all 40 for the first 6 hours, then loses half of what's left every two days. |
| `mode` | up to 25 | Where you'd work: 25 for remote, 17.5 for hybrid, 10 for on-site. |
| `benefits` | up to 20 | How often it mentions pay ranges and benefits, such as "health insurance" or "parental leave". Two mentions get 10 points, and more get closer to 20. |
| `pay` | up to 15 | Yearly pay in US dollars: 0 points up to $40,000, 9 at $80,000 and all 15 from $150,000. |

If a posting doesn't give its date, Job Radar counts from when it
first found it. If it doesn't give its workplace or pay, that part
gets a middle value instead of zero: 12.5 for `mode` and 6 for
`pay`. Pay in another currency also gets 6. A posting that mentions
no benefits gets 0 for `benefits`.

Scores change as postings get older, so a posting can drop out of Curated after a few days.

### Change the threshold

The threshold is the score a posting needs to be Curated. It starts at 60. If Curated shows too much,
raise it; if it shows too little, lower it. Go to **Settings**, change **Curated threshold** and press
**Save**.

### Change the rules

The rules are text in a format called JSON, under **Rules** in Settings. Here's a small change to
start with: leaving out a company you're not interested in.

1. Find this line:

   ```
   "knockouts": [],
   ```

2. Replace it with this, using the company's name as it appears on its postings:

   ```json
   "knockouts": [
     {
       "type": "companyList",
       "id": "not-for-me",
       "companies": ["Example Co"],
       "reason": "Not a company I want to work for"
     }
   ],
   ```

3. Press **Save rules**.

Job Radar checks the rules before it saves them. If something's wrong, it lists what to fix and keeps
your old rules running. Once saved, every posting is scored again. In this example, Example Co's
postings get a score of 0, show **Excluded** in All and never appear in Curated.

You can also change how much each part counts, by changing its `maxPoints`. The four numbers must
still add up to 100.

**To get the original rules back**, press **Load starter rules** and then **Save rules**.

## How long postings are kept

Postings are deleted 7 days after Job Radar first found them, to keep the list short. Saved ones stay.
A deleted posting doesn't come back as new just because the company still lists it.

To keep postings longer or shorter, change **Days to keep** in Settings, from 1 to 90.

Your postings and settings are on your computer only.
[Where Job Radar keeps your data](install.md#where-job-radar-keeps-your-data) shows the folder.
