import { useSignedInUser } from '../auth/signedInUser';
import { QueryResult } from '../forms/QueryResult';
import { useCalendars, useHolidays } from './calendarQueries';
import { HolidayForm } from './HolidayForm';
import { HolidayList } from './HolidayList';
import { ShiftEditor } from './ShiftEditor';
import { ShiftTable } from './ShiftTable';

// The plant calendar and the holiday list. Everyone reads; an Admin edits.
export function CalendarPage() {
  const { canAdminister } = useSignedInUser();
  const calendars = useCalendars();
  const holidays = useHolidays();

  return (
    <section aria-labelledby="calendar-heading">
      <h1 id="calendar-heading">Plant calendar</h1>
      <div className="detail-sections">
        <QueryResult query={calendars}>
          {(loadedCalendars) =>
            loadedCalendars.map((calendar) => (
              <section key={calendar.id} aria-label={calendar.name} className="section-card">
                <div className="section-card-header">
                  <h2>{calendar.name}</h2>
                  <span className="page-message">Time zone: {calendar.timeZone}</span>
                </div>
                <div className="section-card-body section-card-padded">
                  {canAdminister ? <ShiftEditor calendar={calendar} /> : <ShiftTable calendar={calendar} />}
                </div>
              </section>
            ))
          }
        </QueryResult>
        <section className="section-card" aria-label="Holidays">
          <div className="section-card-header">
            <h2>Holidays</h2>
            <span className="page-message">No calendar has working time on a holiday.</span>
          </div>
          <div className="section-card-body">
            <QueryResult query={holidays}>{(loadedHolidays) => <HolidayList holidays={loadedHolidays} canDelete={canAdminister} />}</QueryResult>
          </div>
        </section>
      </div>
      {canAdminister && <HolidayForm />}
    </section>
  );
}
