# Практики документування розробки програмних рішень

Оновлено: 2026-08-17

## Мета і межі

Мета дослідження — визначити практичний набір development-документації для
персонального fork `rvt-mcp`: зберегти контекст досліджень, проєктування,
архітектурних рішень, тестування й експлуатації, але не перевантажити структуру
upstream-проєкту.

Розглядаються documentation-as-code підходи для програмних систем. Формальна
сертифікаційна документація, юридичні записи, управління продуктом і повний
enterprise architecture governance не входять у межі.

## Критерії оцінювання

- яку проблему й аудиторію покриває підхід;
- чи розділяє пропозицію, прийняте рішення, поточну архітектуру та докази;
- чи підтримує статуси, ownership, review і superseding;
- чи працює як versioned Markdown поруч із кодом;
- вартість підтримки й ризик бюрократії;
- придатність для невеликого fork та автоматизованої роботи агентів;
- стан джерела, ліцензія шаблонів і можливість локальної адаптації.

## Пошукове покриття

Локально перевірено наявні research-звіти, сім ADR, product-документ
`docs/file-jobs.md`, правила `.zbt-dev` і development skills. Зовнішній пошук
охопив офіційні матеріали ISO, arc42, C4, MADR/ADR, Rust RFC, Kubernetes KEP,
Diátaxis, Write the Docs, AWS Prescriptive Guidance, OWASP і Google SRE.

Пошук виконувався у два проходи. Спочатку виділено класи артефактів без
ранжування. Потім порівняно чотири гіпотези: лише research+ADR; повний arc42;
RFC-first процес; компактний гібрид кількох підходів.

## Порівняння рішень

| Рішення | Стан і актуальність | Ліцензія | Переваги | Обмеження | Відповідність |
|---|---|---|---|---|---|
| ISO/IEC/IEEE 42010:2022 | Опублікований міжнародний стандарт, редакція 2022 | Стандарт ISO, повний текст платний | Дає правильну модель: stakeholders, concerns, viewpoints, views і model kinds | Не задає процесу, формату чи конкретного шаблону; надмірний як щоденна форма | Використати як концептуальну перевірку повноти, не як шаблон |
| arc42 v9 | Активний open-source шаблон; v9 опубліковано 2025 року | CC BY-SA 4.0 | Покриває цілі, constraints, context, solution strategy, building blocks, runtime, deployment, cross-cutting concepts, quality, risks і glossary | Повний шаблон легко перетворити на великий документ, який ніхто не оновлює | Запозичити скорочений architecture overview, не весь шаблон |
| C4 model | Активний офіційний сайт і tooling ecosystem | Матеріали сайту CC BY 4.0 | Зрозумілі рівні zoom; context і container достатні більшості команд; є dynamic і deployment diagrams | Показує структуру й взаємодію, але не рішення, вимоги чи процес | Основна нотація для кількох корисних діаграм |
| MADR 4.0 | Чинний реліз 4.0.0 від 2024 року; активний ADR ecosystem | MIT або CC0 | Lean Markdown, options/trade-offs, status, decision makers, consequences, confirmation, superseding | Один ADR не описує всю систему й не замінює design spec | Використати як стандарт локальних ADR |
| RFC / Kubernetes KEP | Rust RFC і Kubernetes KEP активно застосовуються для значних змін | Ліцензії відповідних open-source проєктів; копіювання великих шаблонів не потрібне | Фіксує проблему до коду: goals/non-goals, design, alternatives, risks, tests, rollout/rollback, status і reviewers | Повний KEP занадто важкий для малого fork і дрібних змін | Створити короткий власний design-spec template для суттєвих змін |
| Diátaxis | Активна документаційна система, використовується багатьма проєктами | Використовувати як метод; умови матеріалів перевіряти перед копіюванням | Чітко розділяє tutorial, how-to, reference та explanation за потребою читача | Не описує внутрішній процес архітектурних рішень | Застосувати лише до product/user documentation |
| Docs as Code | Зрілий і широко застосовуваний процес | Методологічна практика, не бібліотека | Git, plain text, review, issue tracking і автоматичні перевірки тримають docs поруч зі зміною | Сам по собі не визначає, що саме документувати | Використати як спільний lifecycle для всіх текстових артефактів |
| OWASP Threat Modeling | Maintained Project Guidance, оновлюється протягом lifecycle | Переважно CC BY-SA 4.0 для матеріалів OWASP | Фіксує scope, trust boundaries, threats, mitigations, assumptions і залишкові ризики | Не кожна зміна потребує окремої threat model | Застосовувати за тригерами security/privacy/trust boundary |

Ці підходи не є взаємовиключними. Вони відповідають на різні питання, тому
вибір одного «переможця» створив би прогалини.

## Корисні архітектурні підходи

### Розділяти артефакти за питанням

| Артефакт | Головне питання | Коли створювати |
|---|---|---|
| Research report | Що вже існує і які є докази? | Перед новою значною функцією або дорогим архітектурним вибором |
| Design spec / RFC | Що саме пропонуємо побудувати? | До реалізації суттєвої, ризикової або cross-cutting зміни |
| ADR | Яке значне рішення прийнято і чому? | Коли вибір впливає на структуру, interfaces, quality attributes, dependencies або процес |
| Architecture overview | Як система влаштована зараз? | Для стабільного огляду меж, компонентів, потоків і deployment |
| API/schema reference | Який точний машинний контракт? | Для зовнішніх або міжкомпонентних інтерфейсів; бажано генерувати з коду |
| Test plan | Як доведемо коректність до реалізації? | У design spec або перед складним runtime-тестом |
| Test report | Що фактично перевірено? | Після runtime, upgrade, performance або failure-recovery тесту |
| Runbook / troubleshooting | Як повторити операцію або відновитися після збою? | Для повторюваної чи операційно ризикової процедури |
| Threat model | Що може піти не так із погляду security/privacy? | За появи нової trust boundary, auth, secrets, network або code execution |
| User docs | Як навчитися, виконати задачу, знайти точний контракт або зрозуміти концепцію? | Для опублікованої поведінки; розділяти за Diátaxis |
| Postmortem | Що сталося, чому і як не повторити? | Після значного crash, data loss або операційного інциденту |

### Зберігати простежуваний ланцюжок

Рекомендований потік:

```text
research / spike
→ design spec (proposed)
→ review
→ ADR (accepted decision)
→ issue/PR і реалізація
→ автоматичні тести + runtime test report
→ user docs / changelog / runbook
```

Кожен наступний артефакт має посилатися на попередні, але не дублювати їх.
Research є доказовою базою, spec — змінюваною пропозицією, ADR — історією
прийнятого вибору, а architecture overview — актуальним описом системи.

### Документувати views, а не одну «велику схему»

Для невеликої системи достатньо:

- C4 System Context — користувачі, Revit, Codex/MCP host та зовнішні системи;
- C4 Container — MCP server, Revit add-in, worker/supervisor і persistence;
- Dynamic diagram — ключові lifecycle-послідовності;
- Deployment diagram — процеси, PID-bound workers, discovery і локальні шляхи.

Component/code diagrams створювати лише там, де вони додають інформацію, якої
не видно з коду.

### Керувати lifecycle документа

- Додати `status`, `date`, `owner`, `scope` і `related` до spec та ADR.
- Використовувати статуси spec: `draft`, `proposed`, `accepted`, `implemented`,
  `rejected`, `superseded`.
- Прийнятий ADR не переписувати; нове рішення supersedes старе.
- Актуальну архітектуру оновлювати разом із кодом, який її змінює.
- Для test report фіксувати версію Revit/add-in/server, commit, модель або її
  hash, job ID, вхідні параметри, результат і відомі відхилення.

### Автоматизувати те, що перевіряється механічно

- markdown lint і перевірка broken links;
- перевірка обов'язкового metadata для ADR/spec;
- перевірка унікальних ADR IDs і коректних `superseded-by` links;
- snapshots або schema generation для MCP/API reference;
- PR checklist: design/spec, ADR, tests, user docs і changelog — лише коли
  відповідний тригер справді спрацював.

## Рекомендація

Використати компактний гібрид, а не повний arc42 і не лише ADR. Для
`rvt-mcp` розширити `.zbt-dev/docs/` такою структурою:

```text
.zbt-dev/docs/
├── index.md
├── architecture/
│   ├── overview.md
│   └── diagrams/
├── specs/
├── adr/
├── research/
├── reports/
├── runbooks/
├── threat-models/
└── templates/
```

Мінімальний обов'язковий набір для значної функції:

1. research report — лише коли існує реальна невизначеність або зовнішні
   альтернативи;
2. короткий design spec — проблема, goals/non-goals, current state, proposal,
   interfaces/data flow, alternatives, risks, test plan, rollout/rollback;
3. один або кілька MADR-style ADR — тільки для прийнятих значних рішень;
4. runtime test report із відтворюваними доказами;
5. public docs у `docs/`, якщо поведінка доступна користувачу.

Для дрібного bug fix достатньо issue/PR, тесту й короткого пояснення. Не
створювати research, spec або ADR заради заповнення шаблону.

## Вплив на прототип

Для вже реалізованого session/file-job lifecycle:

- три research-звіти правильно залишаються evidence, а не нормативною
  документацією;
- сім ADR є корисними, але їм варто уніфікувати MADR metadata, `status`,
  `related` і зв'язки superseding;
- `docs/file-jobs.md` правильно залишається product explanation/reference;
- бракує одного design spec, який зводить user scenarios, API contracts,
  goals/non-goals, failure modes, test plan і rollout в єдину пропозицію;
- бракує компактного architecture overview з C4 context/container та двома
  dynamic flows: interactive session і isolated file job;
- фактичний успішний upgrade-тест варто оформити як окремий test report, а raw
  job/Revit logs залишити ignored artifacts.

## Ризики й відкриті питання

- **Documentation drift.** Пом'якшення: змінювати актуальні docs у тому самому
  PR, що й поведінку; генерувати reference зі схем там, де можливо.
- **Template bureaucracy.** Пом'якшення: чіткі triggers; дрібні зміни не
  потребують spec/ADR.
- **Duplication.** Пом'якшення: один source of truth для кожного факту й links
  між research, spec, ADR, code та report.
- **Змішування історії й поточного стану.** Пом'якшення: ADR immutable,
  architecture overview living, test report append-only.
- **Витік локальних шляхів або моделей.** Пом'якшення: curated Markdown
  перевіряється перед Git; raw runs, models і logs залишаються ignored.
- **Upstream pollution.** Текстова `.zbt-dev` видима у fork diff; upstream PR
  потрібно готувати з чистої scope-гілки без `.zbt-dev`.

## Джерела

Усі джерела перевірено 2026-08-17.

1. [ISO/IEC/IEEE 42010:2022 — Architecture description](https://www.iso.org/standard/74393.html) — офіційна сторінка міжнародного стандарту.
2. [arc42](https://arc42.org/) і [arc42 template repository](https://github.com/arc42/arc42-template) — офіційний шаблон та source repository.
3. [C4 model](https://c4model.com/) і [C4 diagrams](https://c4model.com/diagrams) — офіційна документація автора моделі.
4. [MADR 4.0](https://adr.github.io/madr/) — офіційний шаблон Markdown Architectural Decision Records.
5. [AWS ADR process](https://docs.aws.amazon.com/prescriptive-guidance/latest/architectural-decision-records/adr-process.html) — офіційна AWS Prescriptive Guidance.
6. [Rust RFC Book](https://rust-lang.github.io/rfcs/) — офіційний процес design proposals Rust.
7. [Kubernetes Enhancement Proposal process](https://github.com/kubernetes/enhancements/blob/master/keps/sig-architecture/0000-kep-process/README.md) і [KEP template](https://github.com/kubernetes/enhancements/blob/master/keps/NNNN-kep-template/README.md) — офіційні матеріали SIG Architecture.
8. [Diátaxis](https://diataxis.fr/) — офіційна документаційна система.
9. [Docs as Code](https://www.writethedocs.org/guide/docs-as-code/) — Write the Docs community guide.
10. [OWASP Threat Modeling Project](https://owasp.org/www-project-threat-modeling/) — maintained official OWASP guidance.
11. [Google SRE Postmortem Culture](https://sre.google/resources/book-update/postmortem-culture/) — офіційний Google SRE resource hub.

## Історія змін

- 2026-08-17 — створено первинний звіт, порівняно індустріальні підходи й
  сформовано рекомендований documentation stack для `.zbt-dev`.
