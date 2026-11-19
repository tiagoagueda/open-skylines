# People and demographics design

Detailed design for citizens and demographics, built up from Tiago's
answers. Decisions are dated; open points are marked **Open**.

## Already decided (see roadmap Decisions)

- Population is 1:1, simulated one agent per household, with the people
  in it as data.
- Households have daily trip schedules (from A/B Street's trip-based
  demand); at fast paces only a sample of trips is driven.

## Life cycle (decided 19 November 2026)

- People are born, go to school, work, retire and die on real timescales:
  a newborn joins the workforce about 18 game years later.
- Births and deaths are random per person (seeded, so deterministic),
  drawn from age-based rates, so a population never moves in synchronised
  waves of births or deaths. The starting population has a realistic,
  spread-out age structure.

## Migration (decided 19 November 2026)

- Households move in, out and within the map based on jobs, housing cost,
  services and quality of life, compared with neighbouring municipalities
  and the outside world.

## Starting population (decided 19 November 2026)

- Importing an existing real city brings its population and households
  from census data (INE for Portugal; a global population grid where no
  census is available).
- A start from scratch begins empty.

## Who people are (decided 19 November 2026)

- Modelled: age, household type, income, education, health, and whether
  the person is religious.
- Not modelled: ethnicity.
- Religion is one generic attribute (religious or not), with no specific
  faiths. Religious people get a quality-of-life boost from religious
  services nearby.

## City services (decided 19 November 2026)

- **Who runs them** is set by the ruleset. Default ruleset: the
  municipality runs every service (matching the default where every tax is
  local). A Portugal-realistic ruleset gives health and most policing to
  the state, which the player lobbies; schools are shared; fire services
  are local.
- **Staff and capacity.** Service buildings have real capacity (beds,
  classrooms, vehicles, cells) and need staff hired from the local labour
  market at the right skill levels. Staff shortages cut capacity (a nurse
  shortage closes wards).
- **Response.** Fire engines, ambulances, police and other service
  vehicles drive through real traffic. Response time depends on the
  network; emergency priority, bus lanes and signal pre-emption help.
- **Private alternatives.** Private schools, clinics and security firms
  are businesses. Households choose between public and private by price,
  quality and distance.
