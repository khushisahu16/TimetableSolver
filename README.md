# School Timetable Generator

**Tech stack:** .NET 8 · Google OR-Tools · Next.js · PostgreSQL

This project **automatically creates a weekly timetable for the whole school**.

It reads the school's data (classes, subjects, teachers, period timings) and decides **which subject, which teacher, which period** for every class. It follows all the school rules, and it **lists every problem** it finds in the data instead of hiding it.

---

## Result

| | |
| --- | --- |
| Classes scheduled | **30** (Grade 1 to 12) |
| Lessons placed | **1,241 out of 1,241** (every lesson that has a teacher) |
| Teacher clashes | **0** |
| Rule checks passed | **16 / 16** |
| Time taken | about 3 minutes |

* **11 Pre-Primary classes** are not scheduled, because the data has no subject list for them.
* **319 periods are empty**, because the data says no teacher is assigned yet (`UNASSIGNED-TT`). These are listed in the report.

Example output: [`sample-output/full-run.json`](sample-output/full-run.json)

---

## How it works

1. **Read data:** reads the files in the `data/` folder.
2. **Find teachers:** finds the teacher for each class and subject.
3. **Solve:** Google OR-Tools finds a timetable where every rule is true.
4. **Check:** separate code checks the finished timetable again, rule by rule.
5. **Report:** shows class timetables, teacher timetables and data problems.

---

## Main rules

| Rule | Meaning |
| --- | --- |
| H1 | A teacher is in only one class at a time |
| H3 | A class has one subject per period |
| H4 | Nothing in break time |
| H5 | Double periods are back to back, not across a break |
| H7 / H8 | Each subject gets its exact periods per day / week |
| G1 | No Games or Library in periods 1–2 |
| G2 | Grades 11–12: Games and Library not on the same day |
| L1 | English Language and English Literature not on the same day |
| L2 / L3 | No subject across a break; max 3 periods in a row |
| PR-MATH | Maths in the morning if possible (preference) |

Each rule is a separate class in `backend/src/Timetable.Core/Constraints/`.

**Grade 6:** one double period has to be split, because otherwise the timetable is mathematically impossible. The program splits only one per section and reports it.

---

## Data problems found

| Problem | What happens |
| --- | --- |
| Teacher is `UNASSIGNED-TT` | Not scheduled, reported |
| Teacher has 0 periods per week | Teacher kept, periods taken from the subject list, warning shown |
| Subject with no teacher (Grade 8 Maths) | Reported |
| Excel file `TEACHER_CLASS_ALLOCATION.xlsx` missing | Teachers are shared between sections automatically. If the Excel file is added to `data/`, it is used. |

If a timetable is **impossible**, the program explains why in simple words.

---

## Setup

### You need
* Visual Studio 2022 (with **ASP.NET and web development**)
* .NET 8 SDK
* Node.js 20 or 22
* PostgreSQL 16 (optional)

### 1. Database (PostgreSQL)

Open **SQL Shell (psql)** and run:
```sql
CREATE DATABASE timetable;
```

In Visual Studio, right-click **Timetable.Api** → **Manage User Secrets** and add your password:
```json
{
  "ConnectionStrings": {
    "Timetable": "Host=localhost;Port=5432;Database=timetable;Username=postgres;Password=YOUR_PASSWORD"
  }
}
```
The tables are created automatically.

> No PostgreSQL? Set `"PersistenceEnabled": false` in `backend/src/Timetable.Api/appsettings.json`.

### 2. Run the backend

1. Open `backend/TimetableSolver.sln` in Visual Studio.
2. Right-click **Timetable.Api** → **Set as Startup Project**.
3. Press **F5**. Swagger opens at **http://localhost:5080/swagger**.

### 3. Run the website

In a terminal:
```bash
cd frontend
copy .env.example .env.local
npm install
npm run dev
```
Open **http://localhost:3000**.

> If Windows says *"running scripts is disabled"*, use `npm.cmd install` and `npm.cmd run dev`.

### Or run everything with Docker
```bash
docker compose up --build
```

---

## How to use

**Website:** open http://localhost:3000 and click **Generate timetable**. Then open:
* **Class timetables:** the week of any class
* **Teacher timetables:** the week of any teacher
* **Data gaps & checks:** problems and rule results

**Swagger:**
1. `POST /api/timetable/generate` with body `{ "timeLimitSeconds": 180 }`
2. `GET /api/timetable/sections/class-10-lily`
3. `GET /api/timetable/teachers/RVS188`

> In Swagger, delete the example text in the request box and send only your values.

**Command line** (from the `backend` folder):
```bash
dotnet run --project src/Timetable.Cli -c Release -- generate --data ../data --out ../sample-output/full-run.json
```

---

## API

| Method | URL | Use |
| --- | --- | --- |
| POST | `/api/timetable/load-data` | Check the data |
| POST | `/api/timetable/generate` | Create the timetable |
| GET | `/api/timetable/sections/{id}` | One class |
| GET | `/api/timetable/teachers/{code}` | One teacher |
| GET | `/api/timetable/conflicts` | Problems and rule checks |
| GET | `/api/timetable/runs` | Saved runs (database) |

---

## Tests

In Visual Studio: **Test → Test Explorer → Run All**

or:
```bash
cd backend
dotnet test
```

---

## Folders

```text
backend/     .NET API, timetable engine, tests
frontend/    Next.js website
database/    schema.sql (PostgreSQL tables)
data/        school data files
sample-output/  example results
```

---

## Notes

* All teachers are treated as available every period (no off-day data was given).
* Rooms are not scheduled (only 9 rooms, no labs).
* Activities like Games, Karate and Robotics are for the whole class; no single teacher is booked.
* A longer time limit gives a better timetable; 3 minutes is recommended.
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
