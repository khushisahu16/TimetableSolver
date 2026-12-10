# School Timetable Generator

**.NET 8 · Google OR-Tools · Next.js · PostgreSQL**

This project creates a complete weekly timetable for a whole school automatically.

You give it the school's data (classes, subjects, teachers, bell timings). It works out **which subject is taught in which class, in which period, by which teacher**, and follows every school rule. Anything it cannot schedule, for example a subject with no teacher yet, is clearly listed with the reason. Nothing is skipped silently.

---

## Table of contents

1. [What the project does](#1-what-the-project-does)
2. [Result on the school's data](#2-result-on-the-schools-data)
3. [Technology used](#3-technology-used)
4. [How it works (simple explanation)](#4-how-it-works-simple-explanation)
5. [Rules the timetable follows](#5-rules-the-timetable-follows)
6. [Problems found in the data and how they are handled](#6-problems-found-in-the-data-and-how-they-are-handled)
7. [Setup: run it on your computer](#7-setup-run-it-on-your-computer)
8. [How to use it](#8-how-to-use-it)
9. [API endpoints](#9-api-endpoints)
10. [Database](#10-database)
11. [Running the tests](#11-running-the-tests)
12. [Folder structure](#12-folder-structure)
13. [Assumptions and limitations](#13-assumptions-and-limitations)
14. [Troubleshooting](#14-troubleshooting)
15. [Deploying to Azure](#15-deploying-to-azure)

---

## 1. What the project does

Making a school timetable by hand is hard because everything depends on everything else:

* A teacher who teaches 10 different classes can only be in **one** class at a time.
* Every subject needs an exact number of periods per week (for example, Maths 9 periods).
* Some subjects need **double periods** (two periods back to back).
* Games and Library cannot be in the first two periods.
* English Language and English Literature cannot be on the same day.
* … and many more rules.

This project does all of that automatically, for **all classes at the same time**. It also:

* shows the timetable for every **class** and every **teacher**,
* lists every **data problem** (missing teachers, wrong data) with a clear reason,
* re-checks the finished timetable against every rule to prove it is correct,
* explains in plain words **why** a timetable is impossible, if the rules cannot all be met.

---

## 2. Result on the school's data

| What | Result |
| --- | --- |
| Total sections in the school | 41 |
| Sections scheduled | **30** (Grade 1 to Grade 12) |
| Sections not scheduled | 11 Pre-Primary sections: the data has no subject list for them |
| Periods that could be scheduled (a real teacher exists) | **1,241 out of 1,241: all placed** |
| Total periods for 30 sections (30 × 52) | 1,560 |
| Periods left free | 319: all of them are subjects that still have **no teacher assigned** |
| Teacher clashes (same teacher in two classes at once) | **0** |
| Rule checks on the final timetable | **All 16 passed** |
| Time taken | about 3 minutes for the whole school |

The full output is saved in [`sample-output/full-run.json`](sample-output/full-run.json).

> **Why are 319 periods empty?** The school data says *"teacher not assigned yet"* (`UNASSIGNED-TT`) for subjects like English in Grades 2–5 and 9–12. The task says these must **not** be scheduled, so those periods stay free and every one is listed in the report. Once the school assigns teachers, the same program fills them.

---

## 3. Technology used

| Part | Technology | Why |
| --- | --- | --- |
| Timetable engine | **C# + Google OR-Tools (CP-SAT solver)** | A proven, fast tool for "puzzle" problems with many rules |
| Backend | **ASP.NET Core 8 Web API** | REST API to load data, generate and view timetables |
| Database | **PostgreSQL + Entity Framework Core 8** | Saves every generated timetable (history) |
| Frontend | **Next.js 14 (React + TypeScript)** | Website to generate and view timetables |
| API docs | **Swagger** | Try every API from the browser |
| Tests | **xUnit** | Automatic checks of the data loading, rules and solver |
| Extras | Docker Compose, GitHub Actions | One-command run and automatic build/test on GitHub |

---

## 4. How it works (simple explanation)

The program works in **4 steps**:

```text
 ┌──────────────┐    ┌──────────────┐    ┌──────────────┐    ┌──────────────┐
 │ 1. READ DATA │ →  │ 2. FIND      │ →  │ 3. SOLVE     │ →  │ 4. CHECK &   │
 │              │    │    TEACHERS  │    │    (OR-Tools)│    │    REPORT    │
 └──────────────┘    └──────────────┘    └──────────────┘    └──────────────┘
```

### Step 1: Read the data
It reads the files in the `data/` folder:

| File | What it contains |
| --- | --- |
| `sections.json` | All 41 class sections (for example "Grade 10 - Lily") |
| `bell-schedule.json` | Period timings: Mon–Thu 8 periods, Fri–Sat 10 periods, plus breaks |
| `CLASS_WISE_SUBJECTS.md` | Subjects of every class, with periods per week and per day |
| `TEACHER_CLASS_ASSIGNMENTS.md` | Which teacher teaches which subject in which class |
| `scheduling-rules.json` | The rule list and the importance (weight) of the "nice to have" rules |

### Step 2: Find the teacher for each class and subject
For every class section and every subject, it decides which teacher teaches it:

1. Use the teacher assigned to that exact subject.
2. If several teachers teach it in the same class, share the sections between them in turn (round-robin, like the school's existing system).
3. If the subject only has `UNASSIGNED-TT`, it is **not scheduled** and is reported.
4. If there is no row at all, it is reported as "no teacher assignment".

### Step 3: Solve with Google OR-Tools
The timetable is treated like a big puzzle. For each class, subject, day and period the program asks: *"Is this subject taught here: yes or no?"*. That gives about **21,500 yes/no questions**.

Then all the rules are written as conditions, about **18,300** of them. For example:

* *"For each teacher, in each period, at most one class."*
* *"Maths in Grade 10 Lily must appear exactly 9 times in the week."*

OR-Tools then searches for an answer where **every** condition is true. Among the valid answers, it tries to pick the best one (for example, more Maths in the morning).

### Step 4: Check and report
The finished timetable is **checked again by separate code** that does not use the solver, rule by rule. That is the proof that the result is correct. Then it creates:

* a timetable for every class,
* a timetable for every teacher,
* the list of data problems,
* the rule-check report.

---

## 5. Rules the timetable follows

Rule IDs are the same as in `Timetable-Engine-Rules.md`.

### Must-follow rules (hard rules)

| Rule | In simple words | Code |
| --- | --- | --- |
| **H1** | A teacher can be in only one class at a time | `H1TeacherNoDoubleBookingRule` |
| **H2** | A teacher is not given periods on their off days (if given) | `H2TeacherAvailabilityRule` |
| **H3** | A class has only one subject per period | `H3OneLessonPerSlotRule` |
| **H4** | Nothing is scheduled in break times | `SlotGrid`: breaks are never used |
| **H5 / B1** | Double-period subjects get two periods **back to back**, never split across a break | `H5BlockIntegrityRule` |
| **H6** | A subject only on allowed days (if given) | `H6DayRestrictionRule` |
| **H7** | A subject does not go over its daily limit | `H7DailyMaxRule` |
| **H8** | Each subject gets **exactly** its periods per week | `H8WeeklyTotalsRule` |
| **H9** | Fixed activity slots are respected (if given) | `H9FixedSlotsRule` |
| **H10 / DATA-1** | Subjects with 0 periods or no real teacher are not scheduled | `AssignmentResolver` |
| **G1** | Games and Library are never in periods 1–2 | `G1GamesLibraryNotFirstPairRule` |
| **G2** | Grades 11 & 12: Games and Library not on the same day | `G2SeniorGamesLibrarySameDayRule` |
| **L1** | Subjects starting with the same word (English Language / English Literature) are not on the same day | `L1SameFirstWordDayRule` |
| **L2** | A subject does not continue across a break | `L2NoBreakCrossingRule` |
| **L3** | No subject more than 3 periods in a row | `L3MaxConsecutiveRule` |
| **B4** | Two single-period subjects with the same first word are not put together | `B4NoSameFirstWordPairingRule` |
| **T2 / T3** | Only formally assigned teachers are used; sections are shared by round-robin | `AssignmentResolver` |
| **T6** | Activities (Games/Library, Karate, Robotics…) are whole-class periods, so no single teacher is booked | `AssignmentResolver` |
| **P4** | Pre-Primary is not auto-scheduled | `AssignmentResolver` |
| **M1** | Merged sections share the same timetable (if given) | `MergedSectionsRule` |

### Nice-to-have rules (soft rules)

These are followed **as much as possible**. Each time one is broken, a penalty is added, and the solver tries to keep the total penalty low.

| Rule | In simple words | Penalty |
| --- | --- | ---: |
| **PR-MATH** | Maths should be in the morning (periods 1–4) | 10 per period |
| **DB-RULE** | Games / Library at most once per day | 8 |
| **DB-RULE** | At most two Games periods in a row | 8 |
| **H5-SPLIT** | Avoid splitting a double period into two singles | 100 |

### One special case: Grade 6

In Grade 6, every subject except G.K./Moral is a double-period subject. G.K./Moral needs 2 single periods, but a single period must sit next to **another, different** single-period subject, and there is none. **Mathematically, Grade 6 is impossible without splitting one double period.** The program splits exactly **one** per Grade 6 section (the minimum) and reports it. The school's current system does the same thing in its "force-fill" step.

---

## 6. Problems found in the data and how they are handled

Real school data is never perfect. **Nothing is ignored.** Every problem is listed in the report with a reason.

| Problem | What the program does | How many |
| --- | --- | ---: |
| Teacher is `UNASSIGNED-TT` | Not scheduled; the period stays free and is reported | 80 class-subjects |
| A real teacher and `UNASSIGNED-TT` for the same class-subject | Uses the real teacher, with a warning | 16 |
| Teacher assigned with **0 periods per week** | Keeps the teacher and takes the periods from the subject list, with a warning | 66 rows |
| Subject with **no teacher at all** | Reported (Grade 8 Mathematics) | 1 |
| Assignments for subjects not in the curriculum (Dance, Music…) | Listed for information | 62 |
| Teacher off-days are empty in the data | All teachers treated as always available | — |
| Only 9 rooms and no labs for 41 sections | Rooms are not scheduled | — |
| Pre-Primary has no subject list | Not scheduled (rule P4) | 11 sections |

> **Note about the Excel file:** the task mentions `TEACHER_CLASS_ALLOCATION.xlsx` (teacher per **section**), but it was **not included** in the files received. The program therefore works out the teacher per section from the class-level file, using the school's own round-robin rule. **If the Excel file is put into the `data/` folder, it is read automatically**, with no code change.

### When the timetable is impossible

If the rules cannot all be met, the program does not just say "failed". It explains why in plain words. Example from the real data, if the general English teacher covered Grades 11–12:

> *Grade 11 - Lily: English Language (5 periods, max 2/day → at least 3 days) + English Literature (7 periods → at least 4 days) must be on different days (L1) = 7 days, but the week has 6.*

Try it with:
```bash
dotnet run --project src/Timetable.Cli -c Release -- generate --data ../data --alias-over-placeholder
```

---

## 7. Setup: run it on your computer

### What you need

| Software | Version | Download |
| --- | --- | --- |
| Visual Studio 2022 | 17.8 or newer, with the **"ASP.NET and web development"** workload | visualstudio.microsoft.com |
| .NET SDK | 8.0 | dotnet.microsoft.com |
| Node.js | 20 or 22 LTS | nodejs.org |
| PostgreSQL | 14 or newer (tested with 16) | postgresql.org |

> The API also runs **without PostgreSQL**. It then keeps results only in memory. See step 2.

### Step 1: Get the code

```bash
git clone https://github.com/khushisahu16/school-timetable-solver.git
```
(or unzip the project folder)

### Step 2: Set up the database

**Option A: with PostgreSQL (recommended)**

1. Install PostgreSQL and remember the password of the `postgres` user.
2. Create the database. Open **SQL Shell (psql)** and run:
   ```sql
   CREATE DATABASE timetable;
   ```
   (The tables are created automatically the first time the API starts. You can also create them by hand with `\c timetable` and then `\i 'C:/path/to/school-timetable-solver/database/schema.sql'`.)
3. Give the API your password **safely**. In Visual Studio, right-click **Timetable.Api** → **Manage User Secrets** and paste:
   ```json
   {
     "ConnectionStrings": {
       "Timetable": "Host=localhost;Port=5432;Database=timetable;Username=postgres;Password=YOUR_PASSWORD"
     }
   }
   ```
   User secrets are stored outside the project, so your password never goes to GitHub.

**Option B: without PostgreSQL**

Open `backend/src/Timetable.Api/appsettings.json` and set:
```json
"PersistenceEnabled": false
```

### Step 3: Run the backend (API) in Visual Studio 2022

1. Open `backend/TimetableSolver.sln`.
2. **Build → Rebuild Solution**. NuGet packages download automatically.
3. Right-click **Timetable.Api** → **Set as Startup Project**.
4. Press **F5**.
5. The browser opens **Swagger** at **http://localhost:5080/swagger**.

The console should show `PostgreSQL persistence enabled` (or `Persistence disabled` with option B).

**Without Visual Studio** (any terminal):
```bash
cd backend
dotnet run --project src/Timetable.Api
```

### Step 4: Run the frontend (website)

Keep the API running. Open a new terminal (in Visual Studio: **View → Terminal**):

```bash
cd frontend
copy .env.example .env.local      # Mac/Linux: cp .env.example .env.local
npm install
npm run dev
```

Open **http://localhost:3000**.

> **Windows tip:** if you get *"running scripts is disabled on this system"*, run this once:
> `Set-ExecutionPolicy -Scope CurrentUser -ExecutionPolicy RemoteSigned`
> or use `npm.cmd install` and `npm.cmd run dev` instead.

### Option: run everything with Docker (one command)

If Docker Desktop is installed:
```bash
docker compose up --build
```
* Website: http://localhost:3000
* API: http://localhost:5080/swagger
* Database: PostgreSQL in a container (user `postgres`, password `postgres`)

---

## 8. How to use it

### Using the website (http://localhost:3000)

1. On **Overview**, choose a time limit (**3 minutes** gives the best result) and click **Generate timetable**.
2. When it finishes, you see the **whole-school view**: one row per class, one coloured square per period. **Yellow squares** are free periods (no teacher yet).
3. **Class timetables**: choose any class and see its full week. Wide boxes are double periods, and the thick line marks a break.
4. **Teacher timetables**: choose any teacher and see where they are each period.
5. **Data gaps & checks**: the rule-check results and every data problem, with search and filters.

### Using Swagger (http://localhost:5080/swagger)

1. **POST `/api/timetable/load-data`** → **Try it out** → body `{}` → **Execute**: checks the data.
2. **POST `/api/timetable/generate`** → body `{ "timeLimitSeconds": 180 }` → **Execute**: makes the timetable (about 3 minutes).
3. **GET `/api/timetable/sections/class-10-lily`**: one class's timetable.

> **Important:** Swagger fills the request box with example values like `"sectionIds": ["string"]`. **Delete them and send only `{}`** (or the options you want), otherwise nothing gets scheduled.

### Using the command line (no website, no database)

From the `backend` folder:
```bash
# Check the data
dotnet run --project src/Timetable.Cli -c Release -- load --data ../data --out ../sample-output/load-report.json

# Make the full timetable
dotnet run --project src/Timetable.Cli -c Release -- generate --data ../data --out ../sample-output/full-run.json
```

Useful options:

| Option | What it does |
| --- | --- |
| `--time 60` | Time limit in seconds (default 180) |
| `--sections class-10-lily,class-10-lavender` | Only these classes (fast testing) |
| `--strict-blocks` | Never split double periods (Grade 6 becomes impossible) |
| `--alias-over-placeholder` | Use the general English teacher instead of `UNASSIGNED-TT` (Grades 11–12 become impossible) |
| `--zero-workload exclude` | Ignore teachers whose workload is 0 |

---

## 9. API endpoints

| Method | URL | What it does |
| --- | --- | --- |
| POST | `/api/timetable/load-data` | Reads and checks the data, lists problems |
| POST | `/api/timetable/generate` | Creates the timetable |
| GET | `/api/timetable/result` | The latest full result |
| GET | `/api/timetable/sections` | Timetables of all classes |
| GET | `/api/timetable/sections/{id}` | One class, for example `class-10-lily` |
| GET | `/api/timetable/teachers` | Timetables of all teachers |
| GET | `/api/timetable/teachers/{code}` | One teacher, for example `RVS188` |
| GET | `/api/timetable/conflicts` | Data problems and rule checks |
| GET | `/api/timetable/runs` | All saved runs (from PostgreSQL) |
| GET | `/api/timetable/runs/{id}` | One saved run |
| GET | `/api/timetable/status` | Is a timetable being generated right now? |
| GET | `/api/info` | Data folder and database connection status |
| GET | `/health` | Health check |

**Options for `/generate`** (all optional):
```json
{
  "timeLimitSeconds": 180,
  "strictBlocks": false,
  "aliasOverridesPlaceholder": false,
  "zeroWorkloadPolicy": "Reconcile",
  "sectionIds": ["class-10-lily"]
}
```

> The GET endpoints return **404** until a timetable has been generated. After a restart, the last saved run is loaded from PostgreSQL automatically.

---

## 10. Database

Every generated timetable is saved in PostgreSQL. The script is in [`database/schema.sql`](database/schema.sql).

| Table | What it stores |
| --- | --- |
| `timetable_runs` | One row per generation: status, time taken, summary and the full result (JSON) |
| `timetable_lessons` | One row per period: class, day, period, subject, teacher |
| `timetable_conflicts` | Every data problem and solver message |
| `dataset_loads` | Every data check (`load-data`) |

**Useful queries** (run in psql after `\c timetable`):

```sql
-- All saved runs
SELECT id, created_at, status, sections_scheduled, slots_scheduled
FROM timetable_runs ORDER BY created_at DESC;

-- Grade 10 - Lily timetable from the latest run
SELECT day, period, subject, teacher_name
FROM timetable_lessons
WHERE run_id = (SELECT id FROM timetable_runs ORDER BY created_at DESC LIMIT 1)
  AND section_id = 'class-10-lily'
ORDER BY day_number, period;

-- Proof that no teacher is in two classes at once (must return 0 rows)
SELECT teacher_code, day, period, count(*)
FROM timetable_lessons
WHERE run_id = (SELECT id FROM timetable_runs ORDER BY created_at DESC LIMIT 1)
  AND teacher_code IS NOT NULL
GROUP BY teacher_code, day, period
HAVING count(*) > 1;
```

---

## 11. Running the tests

**In Visual Studio:** **Test → Test Explorer → Run All**.

**In a terminal:**
```bash
cd backend
dotnet test --filter "Category!=FullRun"   # quick tests (about 1 minute)
dotnet test                               # everything, including the full school (about 4 minutes)
```

The tests check:

* the data files are read correctly (41 sections, 52 periods per week, 44 teachers…),
* teachers are matched correctly (unassigned subjects are reported, round-robin works),
* real timetables are solved and pass every rule check,
* impossible cases are detected and explained,
* the Excel file loader works.

---

## 12. Folder structure

```text
school-timetable-solver/
├── backend/
│   ├── TimetableSolver.sln            ← open this in Visual Studio
│   ├── src/
│   │   ├── Timetable.Core/            ← the timetable engine
│   │   │   ├── Data/                  read files, match teachers
│   │   │   ├── Constraints/           one class per rule (H1, H3, G1, L1…)
│   │   │   ├── Solver/                runs OR-Tools, explains impossible cases
│   │   │   └── Reporting/             builds output, re-checks every rule
│   │   ├── Timetable.Api/             ← Web API (Swagger, PostgreSQL)
│   │   └── Timetable.Cli/             ← command-line tool
│   └── tests/Timetable.Tests/         ← automatic tests
├── frontend/                          ← Next.js website
├── database/schema.sql                ← PostgreSQL tables
├── data/                              ← school data files
├── sample-output/                     ← example results (JSON)
├── docker-compose.yml                 ← run everything with Docker
└── .github/workflows/ci.yml           ← automatic build and test on GitHub
```

---

## 13. Assumptions and limitations

* **Teacher per section** is worked out from the class-level file, because the Excel file was not provided (see section 6).
* **All teachers are available every period**, because the school data has no off-day information.
* **Rooms are not scheduled**: only 9 rooms and no labs for 41 sections.
* **Activities** (Games/Library, Karate, Robotics…) run for the whole class; their instructors are shown but not booked.
* **"Morning"** means periods 1–4 (before lunch).
* **Result quality:** all must-follow rules are always met. More time gives better "nice-to-have" results; 3 minutes is recommended.
* **Generating takes about 3 minutes** and the request waits for it. A production version would run it as a background job.
* Login/authentication was not required by the task and is not included.

---

## 14. Troubleshooting

| Problem | Solution |
| --- | --- |
| `npm` is not recognised | Install Node.js, then **restart Visual Studio** |
| *"running scripts is disabled on this system"* | `Set-ExecutionPolicy -Scope CurrentUser -ExecutionPolicy RemoteSigned`, or use `npm.cmd` |
| Swagger result shows 0 sections | The request box had Swagger's example values. Send only `{}` |
| GET endpoints return 404 | No timetable yet. Run **POST /generate** first |
| Website says "Can't reach the API" | Start the API (F5) and check `.env.local` has `NEXT_PUBLIC_API_URL=http://localhost:5080` |
| Runs not visible in the database | Check which database the API uses with **GET `/api/info`**, then `\c timetable` in psql. The API creates the database named in the connection string. |
| `PostgreSQL not reachable` in the console | Wrong password or PostgreSQL not running. Check the connection string in User Secrets |
| `DllNotFoundException` for OR-Tools | Use 64-bit Windows and install the latest Microsoft Visual C++ Redistributable (x64) |
| Generate seems stuck | Normal: it takes up to the time limit (3 minutes) |

---

## 15. Deploying to Azure

* **API:** Azure App Service (Linux, .NET 8), using `backend/Dockerfile`. Set the connection string in App Settings. Choose a plan with several CPU cores; the solver uses all of them.
* **Database:** Azure Database for PostgreSQL (Flexible Server). Run `database/schema.sql` or let the API create the tables.
* **Website:** Azure App Service (Node 20), using `frontend/Dockerfile`, with `NEXT_PUBLIC_API_URL` set to the API address.
* **CI/CD:** the GitHub Actions workflow already builds and tests the project; a deploy step can be added, or the same pipeline can run in Azure DevOps with tasks tracked in Azure Boards.
