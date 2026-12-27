import React, { useState, useMemo } from 'react';
import {
  Location,
  Desk,
  Booking,
  DailyOccupancyReportRow,
} from '../types/deskBooking';
import { getTodayIsoDate, formatIsoDate } from '../utils/dateUtils';
import { isActiveBookingStatus, makeDateLocationKey } from '../utils/bookingIndex';
import { buildCsvContent, downloadCsvBlob } from '../utils/csvExport';
import { fetchAllMatchingBookings } from '../services/apiClient';
import { getCurrentIdToken } from '../services/authService';
import { useDailyOccupancyReport } from '../hooks/useAdminQueries';
import {
  X,
  Download,
  CheckCircle2,
  TrendingUp,
  FileSpreadsheet,
  AlertCircle,
} from 'lucide-react';

interface DailyOccupancyReportModalProps {
  isOpen: boolean;
  onClose: () => void;
  locations: Location[];
  desks: Desk[];
  bookings: Booking[];
  initialLocationId?: string;
}

export const DailyOccupancyReportModal: React.FC<DailyOccupancyReportModalProps> = ({
  isOpen,
  onClose,
  locations,
  desks,
  bookings,
  initialLocationId
}) => {
  const [selectedLocationId, setSelectedLocationId] = useState<string>(
    initialLocationId && initialLocationId !== 'all' ? initialLocationId : (locations[0]?.id || 'all')
  );
  const [startDate, setStartDate] = useState<string>(() => {
    const today = new Date(`${getTodayIsoDate()}T00:00:00`);
    return formatIsoDate(new Date(today.getFullYear(), today.getMonth(), 1));
  });
  const [endDate, setEndDate] = useState<string>(() => {
    const today = new Date(`${getTodayIsoDate()}T00:00:00`);
    return formatIsoDate(new Date(today.getFullYear(), today.getMonth() + 1, 0));
  });
  const [reportFormat, setReportFormat] = useState<'daily_summary' | 'detailed_attendance'>('daily_summary');
  const [isExporting, setIsExporting] = useState<boolean>(false);
  const [successToast, setSuccessToast] = useState<string | null>(null);
  const [exportError, setExportError] = useState<string | null>(null);

  // Generate continuous list of dates between start and end (hooks must run unconditionally)
  const dateRange = useMemo(() => {
    if (!startDate || !endDate || startDate > endDate) return [];
    const dates: string[] = [];
    const current = new Date(`${startDate}T00:00:00`);
    const end = new Date(`${endDate}T00:00:00`);

    // Guard against excessive range (> 120 days)
    let count = 0;
    while (current <= end && count < 120) {
      dates.push(formatIsoDate(current));
      current.setDate(current.getDate() + 1);
      count++;
    }
    return dates;
  }, [startDate, endDate]);

  // Target locations
  const targetLocations = useMemo(() => {
    if (selectedLocationId === 'all') return locations;
    return locations.filter(l => l.id === selectedLocationId);
  }, [selectedLocationId, locations]);

  // Pre-index active desk counts per location for O(1) card and summary lookups
  const { activeDeskCountByLocation, totalActiveDesks } = useMemo(() => {
    const counts = new Map<string, number>();
    let total = 0;
    for (const desk of desks) {
      if (desk.status !== 'active') continue;
      counts.set(desk.locationId, (counts.get(desk.locationId) ?? 0) + 1);
      total++;
    }
    return { activeDeskCountByLocation: counts, totalActiveDesks: total };
  }, [desks]);

  // Authoritative server-side report query (not limited by 90-day / 500-row client hydration cap)
  const serverReportQuery = useDailyOccupancyReport({
    enabled: isOpen && dateRange.length > 0,
    locationId: selectedLocationId === 'all' ? undefined : selectedLocationId,
    startDate,
    endDate,
  });

  // O(D + B) local fallback while server query is loading or unavailable (e.g., SSR/unauthenticated preview)
  const localReportFallback = useMemo(() => {
    interface Bucket {
      deskIds: Set<string>;
      names: Set<string>;
      departments: Set<string>;
      morningCount: number;
      afternoonCount: number;
      fullDayCount: number;
      checkedInCount: number;
      cancellationsCount: number;
    }

    const buckets = new Map<string, Bucket>();
    const uniqueEmployeeIds = new Set<string>();

    for (const b of bookings) {
      if (b.date < startDate || b.date > endDate) continue;
      if (selectedLocationId !== 'all' && b.locationId !== selectedLocationId) continue;

      const key = makeDateLocationKey(b.date, b.locationId);
      let bucket = buckets.get(key);
      if (!bucket) {
        bucket = {
          deskIds: new Set<string>(),
          names: new Set<string>(),
          departments: new Set<string>(),
          morningCount: 0,
          afternoonCount: 0,
          fullDayCount: 0,
          checkedInCount: 0,
          cancellationsCount: 0,
        };
        buckets.set(key, bucket);
      }

      if (b.status === 'cancelled') {
        bucket.cancellationsCount++;
      } else if (isActiveBookingStatus(b.status)) {
        bucket.deskIds.add(b.deskId);
        uniqueEmployeeIds.add(b.userId);
        bucket.names.add(b.userName);
        bucket.departments.add(b.userDepartment);
        if (b.slot === 'morning') bucket.morningCount++;
        else if (b.slot === 'afternoon') bucket.afternoonCount++;
        else if (b.slot === 'full_day') bucket.fullDayCount++;
        if (b.status === 'checked_in') bucket.checkedInCount++;
      }
    }

    const rows: DailyOccupancyReportRow[] = [];
    let totalRates = 0;
    let totalBookings = 0;
    let totalCancellations = 0;

    for (const date of dateRange) {
      for (const loc of targetLocations) {
        const totalDesks = activeDeskCountByLocation.get(loc.id) ?? 0;
        const bucket = buckets.get(makeDateLocationKey(date, loc.id));

        if (bucket) {
          const bookedDesksCount = bucket.deskIds.size;
          const occupancyRate =
            totalDesks > 0 ? Math.round((bookedDesksCount / totalDesks) * 100) : 0;

          totalRates += occupancyRate;
          totalBookings += bucket.morningCount + bucket.afternoonCount + bucket.fullDayCount;
          totalCancellations += bucket.cancellationsCount;

          rows.push({
            date,
            locationId: loc.id,
            locationName: loc.name,
            city: loc.city,
            country: loc.country,
            totalDesks,
            bookedDesksCount,
            occupancyRate,
            morningCount: bucket.morningCount,
            afternoonCount: bucket.afternoonCount,
            fullDayCount: bucket.fullDayCount,
            checkedInCount: bucket.checkedInCount,
            uniqueAttendeesCount: bucket.names.size,
            attendeeNames: Array.from(bucket.names).join('; '),
            attendeeDepartments: Array.from(bucket.departments).join('; '),
            cancellationsCount: bucket.cancellationsCount,
          });
        } else {
          rows.push({
            date,
            locationId: loc.id,
            locationName: loc.name,
            city: loc.city,
            country: loc.country,
            totalDesks,
            bookedDesksCount: 0,
            occupancyRate: 0,
            morningCount: 0,
            afternoonCount: 0,
            fullDayCount: 0,
            checkedInCount: 0,
            uniqueAttendeesCount: 0,
            attendeeNames: '',
            attendeeDepartments: '',
            cancellationsCount: 0,
          });
        }
      }
    }

    const avgOccupancy = rows.length > 0 ? Math.round(totalRates / rows.length) : 0;
    return {
      rows,
      avgOccupancy,
      totalBookings,
      uniqueEmployees: uniqueEmployeeIds.size,
      totalCancellations,
    };
  }, [
    dateRange,
    targetLocations,
    activeDeskCountByLocation,
    bookings,
    selectedLocationId,
    startDate,
    endDate,
  ]);

  const effectiveReport = serverReportQuery.data ?? localReportFallback;
  const dailySummaryData = effectiveReport.rows;
  const aggregateMetrics = {
    avgOccupancy: effectiveReport.avgOccupancy,
    totalBookings: effectiveReport.totalBookings,
    uniqueEmployees: effectiveReport.uniqueEmployees,
    totalCancellations: effectiveReport.totalCancellations,
  };

  const locSlug = useMemo(() => {
    if (selectedLocationId === 'all') return 'all-locations';
    return (
      locations
        .find(l => l.id === selectedLocationId)
        ?.name.split('(')[0]
        .trim()
        .toLowerCase()
        .replace(/\s+/g, '-') || 'office'
    );
  }, [selectedLocationId, locations]);

  // Early return AFTER all hooks to comply with React Rules of Hooks
  if (!isOpen) return null;

  // Presets handler
  const handleApplyPreset = (preset: 'this_month' | 'past_7' | 'past_30' | 'next_14') => {
    const todayIso = getTodayIsoDate();
    const today = new Date(`${todayIso}T00:00:00`);

    if (preset === 'this_month') {
      const firstDay = new Date(today.getFullYear(), today.getMonth(), 1);
      const lastDay = new Date(today.getFullYear(), today.getMonth() + 1, 0);
      setStartDate(formatIsoDate(firstDay));
      setEndDate(formatIsoDate(lastDay));
    } else if (preset === 'past_7') {
      const start = new Date(today);
      start.setDate(today.getDate() - 7);
      setStartDate(formatIsoDate(start));
      setEndDate(todayIso);
    } else if (preset === 'past_30') {
      const start = new Date(today);
      start.setDate(today.getDate() - 30);
      setStartDate(formatIsoDate(start));
      setEndDate(todayIso);
    } else if (preset === 'next_14') {
      const end = new Date(today);
      end.setDate(today.getDate() + 14);
      setStartDate(todayIso);
      setEndDate(formatIsoDate(end));
    }
  };

  // CSV Generator & Blob Downloader (no data: URI length cap)
  const handleDownloadCSV = async () => {
    setIsExporting(true);
    setExportError(null);

    try {
      const filename = `deskination-${reportFormat === 'daily_summary' ? 'daily-occupancy' : 'attendance-roster'}-${locSlug}-${startDate}-to-${endDate}.csv`;

      if (reportFormat === 'daily_summary') {
        const headers = [
          'Date',
          'Office Location',
          'City',
          'Country',
          'Total Active Desks',
          'Unique Desks Occupied',
          'Occupancy Rate (%)',
          'Morning Slots Booked',
          'Afternoon Slots Booked',
          'Full Day Slots Booked',
          'Check-Ins Recorded',
          'Attendee Headcount',
          'Attendee Names',
          'Departments Represented',
          'Cancellations',
        ];

        const rows = dailySummaryData.map(r => [
          r.date,
          r.locationName,
          r.city,
          r.country,
          r.totalDesks,
          r.bookedDesksCount,
          `${r.occupancyRate}%`,
          r.morningCount,
          r.afternoonCount,
          r.fullDayCount,
          r.checkedInCount,
          r.uniqueAttendeesCount,
          r.attendeeNames,
          r.attendeeDepartments,
          r.cancellationsCount,
        ]);

        downloadCsvBlob(filename, buildCsvContent(headers, rows));
      } else {
        const token = await getCurrentIdToken();
        const targetBookings = token
          ? await fetchAllMatchingBookings({
              locationId: selectedLocationId === 'all' ? undefined : selectedLocationId,
              startDate,
              endDate,
            })
          : bookings.filter(b => {
              if (selectedLocationId !== 'all' && b.locationId !== selectedLocationId) return false;
              return b.date >= startDate && b.date <= endDate;
            });

        const sortedBookings = [...targetBookings].sort((a, b) => a.date.localeCompare(b.date));

        const headers = [
          'Booking ID',
          'Date',
          'Location Name',
          'Floor Name',
          'Desk Code',
          'Desk Name',
          'Employee Name',
          'Employee Email',
          'Department',
          'Slot Type',
          'Attendance Status',
          'Check-In Timestamp',
          'Created At',
          'Booking Notes',
        ];

        const rows = sortedBookings.map(b => [
          b.id,
          b.date,
          b.locationName,
          b.floorName,
          b.deskCode,
          b.deskName,
          b.userName,
          b.userEmail,
          b.userDepartment,
          b.slot,
          b.status,
          b.checkInAt || 'Not Checked In',
          b.createdAt,
          b.notes || '',
        ]);

        downloadCsvBlob(filename, buildCsvContent(headers, rows));
      }

      setSuccessToast(`Report exported successfully! Downloaded: ${filename}`);
      setTimeout(() => setSuccessToast(null), 4000);
    } catch (err) {
      setExportError(
        err instanceof Error ? err.message : 'Failed to export CSV report.'
      );
    } finally {
      setIsExporting(false);
    }
  };

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-slate-900/50 backdrop-blur-xs p-4">
      <div className="bg-white rounded-xl shadow-2xl border border-slate-200 w-full max-w-2xl overflow-hidden animate-in fade-in zoom-in-95 duration-150">
        
        {/* Modal Header */}
        <div className="flex items-center justify-between px-6 py-4 border-b border-slate-100 bg-slate-50/50">
          <div className="flex items-center gap-2.5">
            <div className="w-8 h-8 rounded-lg bg-indigo-600 text-white flex items-center justify-center">
              <FileSpreadsheet className="w-4 h-4" />
            </div>
            <div>
              <h3 className="text-base font-semibold text-slate-900">
                Export Daily Desk Occupancy &amp; Attendance Report
              </h3>
              <p className="text-xs text-slate-500">
                Generate CSV records for workplace analytics, hybrid attendance, and facilities planning
              </p>
            </div>
          </div>
          <button 
            onClick={onClose}
            className="text-slate-400 hover:text-slate-600 p-1.5 rounded-lg hover:bg-slate-100 transition-colors"
          >
            <X className="w-5 h-5" />
          </button>
        </div>

        {/* Toast */}
        {successToast && (
          <div className="mx-6 mt-4 p-3 bg-emerald-50 border border-emerald-200 rounded-lg text-emerald-800 text-xs font-medium flex items-center gap-2">
            <CheckCircle2 className="w-4 h-4 text-emerald-600 shrink-0" />
            <span>{successToast}</span>
          </div>
        )}

        {(exportError || serverReportQuery.error) && (
          <div className="mx-6 mt-4 p-3 bg-rose-50 border border-rose-200 rounded-lg text-rose-800 text-xs font-medium flex items-center gap-2">
            <AlertCircle className="w-4 h-4 text-rose-600 shrink-0" />
            <span>{exportError || serverReportQuery.error}</span>
          </div>
        )}

        {/* Modal Form Body */}
        <div className="p-6 space-y-5 max-h-[72vh] overflow-y-auto">
          
          {/* 1. Location Selector */}
          <div className="space-y-1.5">
            <label className="block text-xs font-semibold text-slate-700">
              Select Office Location
            </label>
            <div className="grid grid-cols-1 sm:grid-cols-4 gap-2">
              <button
                type="button"
                onClick={() => setSelectedLocationId('all')}
                className={`p-3 rounded-lg border text-left transition-all ${
                  selectedLocationId === 'all'
                    ? 'border-indigo-600 bg-indigo-50/60 ring-1 ring-indigo-600'
                    : 'border-slate-200 hover:border-slate-300 bg-white text-slate-700'
                }`}
              >
                <div className="text-xs font-semibold text-slate-900">All Offices</div>
                <div className="text-[11px] text-slate-500 mt-0.5">Global Rollup</div>
                <div className="text-[10px] text-indigo-700 font-mono mt-1">
                  {totalActiveDesks} total desks
                </div>
              </button>

              {locations.map(loc => {
                const deskCount = activeDeskCountByLocation.get(loc.id) ?? 0;
                const isSelected = selectedLocationId === loc.id;

                return (
                  <button
                    key={loc.id}
                    type="button"
                    onClick={() => setSelectedLocationId(loc.id)}
                    className={`p-3 rounded-lg border text-left transition-all ${
                      isSelected
                        ? 'border-indigo-600 bg-indigo-50/60 ring-1 ring-indigo-600'
                        : 'border-slate-200 hover:border-slate-300 bg-white text-slate-700'
                    }`}
                  >
                    <div className="text-xs font-semibold text-slate-900 truncate">{loc.name.split('(')[0]}</div>
                    <div className="text-[11px] text-slate-500 mt-0.5">{loc.city}</div>
                    <div className="text-[10px] text-indigo-700 font-mono mt-1">
                      {deskCount} desks
                    </div>
                  </button>
                );
              })}
            </div>
          </div>

          {/* 2. Date Range & Presets */}
          <div className="space-y-2">
            <div className="flex items-center justify-between">
              <label className="block text-xs font-semibold text-slate-700">
                Reporting Date Window
              </label>

              {/* Quick Preset Buttons */}
              <div className="flex items-center gap-1 text-[11px]">
                <button
                  type="button"
                  onClick={() => handleApplyPreset('this_month')}
                  className="px-2 py-0.5 rounded bg-slate-100 hover:bg-slate-200 text-slate-700 font-medium"
                >
                  This Month
                </button>
                <button
                  type="button"
                  onClick={() => handleApplyPreset('past_7')}
                  className="px-2 py-0.5 rounded bg-slate-100 hover:bg-slate-200 text-slate-700 font-medium"
                >
                  Past 7 Days
                </button>
                <button
                  type="button"
                  onClick={() => handleApplyPreset('next_14')}
                  className="px-2 py-0.5 rounded bg-slate-100 hover:bg-slate-200 text-slate-700 font-medium"
                >
                  Next 14 Days
                </button>
              </div>
            </div>

            <div className="grid grid-cols-2 gap-3">
              <div>
                <span className="block text-[11px] text-slate-500 mb-1">Start Date</span>
                <input
                  type="date"
                  value={startDate}
                  onChange={e => setStartDate(e.target.value)}
                  className="w-full text-xs px-3 py-2 border border-slate-300 rounded-lg font-mono focus:outline-none focus:ring-1 focus:ring-slate-900"
                />
              </div>
              <div>
                <span className="block text-[11px] text-slate-500 mb-1">End Date</span>
                <input
                  type="date"
                  value={endDate}
                  min={startDate}
                  onChange={e => setEndDate(e.target.value)}
                  className="w-full text-xs px-3 py-2 border border-slate-300 rounded-lg font-mono focus:outline-none focus:ring-1 focus:ring-slate-900"
                />
              </div>
            </div>
          </div>

          {/* 3. Report Granularity / Format Selection */}
          <div className="space-y-1.5">
            <label className="block text-xs font-semibold text-slate-700">
              CSV Report Format
            </label>
            <div className="grid grid-cols-2 gap-3">
              <button
                type="button"
                onClick={() => setReportFormat('daily_summary')}
                className={`p-3 rounded-lg border text-left transition-all ${
                  reportFormat === 'daily_summary'
                    ? 'border-slate-900 bg-slate-900 text-white'
                    : 'border-slate-200 bg-white hover:border-slate-300 text-slate-700'
                }`}
              >
                <div className="text-xs font-semibold">Daily Occupancy Summary</div>
                <div className={`text-[11px] mt-1 ${reportFormat === 'daily_summary' ? 'text-slate-300' : 'text-slate-500'}`}>
                  1 row per day showing capacity, booked desks, occupancy rate %, slot breakdown, and attendee headcount.
                </div>
              </button>

              <button
                type="button"
                onClick={() => setReportFormat('detailed_attendance')}
                className={`p-3 rounded-lg border text-left transition-all ${
                  reportFormat === 'detailed_attendance'
                    ? 'border-slate-900 bg-slate-900 text-white'
                    : 'border-slate-200 bg-white hover:border-slate-300 text-slate-700'
                }`}
              >
                <div className="text-xs font-semibold">Individual Attendance Log</div>
                <div className={`text-[11px] mt-1 ${reportFormat === 'detailed_attendance' ? 'text-slate-300' : 'text-slate-500'}`}>
                  Detailed line-by-line employee log with desk codes, check-in timestamps, and departments.
                </div>
              </button>
            </div>
          </div>

          {/* 4. Live Report Preview Metrics */}
          <div className="bg-slate-50 rounded-xl border border-slate-200 p-4 space-y-3">
            <div className="flex items-center justify-between text-xs">
              <span className="font-semibold text-slate-900 flex items-center gap-1.5">
                <TrendingUp className="w-4 h-4 text-indigo-600" />
                Report Metrics Preview ({dateRange.length} Days Analyzed)
                {serverReportQuery.isLoading && (
                  <span className="text-[11px] font-normal text-indigo-600 ml-1">
                    Syncing…
                  </span>
                )}
              </span>
              <span className="text-slate-500 font-mono text-[11px]">
                {startDate} → {endDate}
              </span>
            </div>

            <div className="grid grid-cols-4 gap-2 text-center">
              <div className="bg-white p-2.5 rounded-lg border border-slate-200">
                <div className="text-[11px] text-slate-500">Avg Occupancy</div>
                <div className="text-base font-bold text-slate-900 font-mono tabular-nums mt-0.5">
                  {aggregateMetrics.avgOccupancy}%
                </div>
              </div>
              <div className="bg-white p-2.5 rounded-lg border border-slate-200">
                <div className="text-[11px] text-slate-500">Desk Bookings</div>
                <div className="text-base font-bold text-slate-900 font-mono tabular-nums mt-0.5">
                  {aggregateMetrics.totalBookings}
                </div>
              </div>
              <div className="bg-white p-2.5 rounded-lg border border-slate-200">
                <div className="text-[11px] text-slate-500">Unique Staff</div>
                <div className="text-base font-bold text-slate-900 font-mono tabular-nums mt-0.5">
                  {aggregateMetrics.uniqueEmployees}
                </div>
              </div>
              <div className="bg-white p-2.5 rounded-lg border border-slate-200">
                <div className="text-[11px] text-slate-500">Cancellations</div>
                <div className="text-base font-bold text-slate-900 font-mono tabular-nums mt-0.5">
                  {aggregateMetrics.totalCancellations}
                </div>
              </div>
            </div>

            {/* Quick table preview of top 4 rows */}
            <div className="border border-slate-200 rounded-lg overflow-hidden bg-white">
              <div className="px-3 py-1.5 bg-slate-100/70 border-b border-slate-200 text-[11px] font-semibold text-slate-700 flex justify-between">
                <span>Sample Data Rows</span>
                <span className="text-slate-500 font-normal">{dailySummaryData.length} total rows generated</span>
              </div>
              <div className="overflow-x-auto max-h-32 divide-y divide-slate-100 text-xs">
                {dailySummaryData.slice(0, 4).map((row, idx) => (
                  <div key={`${row.date}-${row.locationId}-${idx}`} className="px-3 py-1.5 flex items-center justify-between text-[11px] text-slate-700">
                    <span className="font-mono font-medium text-slate-900">{row.date}</span>
                    <span className="truncate max-w-[140px] text-slate-600">{row.locationName.split('(')[0]}</span>
                    <span className="font-mono font-semibold text-slate-900">{row.occupancyRate}% ({row.bookedDesksCount}/{row.totalDesks})</span>
                    <span className="text-slate-500">{row.uniqueAttendeesCount} attendees</span>
                  </div>
                ))}
              </div>
            </div>

          </div>

        </div>

        {/* Modal Action Bar */}
        <div className="bg-slate-50 px-6 py-3.5 border-t border-slate-100 flex items-center justify-between">
          <button
            type="button"
            onClick={onClose}
            className="px-4 py-2 text-xs font-medium text-slate-600 hover:text-slate-900 transition-colors"
          >
            Cancel
          </button>

          <button
            type="button"
            onClick={() => void handleDownloadCSV()}
            disabled={isExporting || dateRange.length === 0}
            className="px-5 py-2 text-xs font-medium text-white bg-slate-900 hover:bg-slate-800 disabled:bg-slate-300 rounded-lg shadow-xs flex items-center gap-2 transition-colors"
          >
            <Download className="w-3.5 h-3.5" />
            <span>
              {isExporting
                ? 'Preparing CSV…'
                : `Download CSV Report (${dailySummaryData.length} records)`}
            </span>
          </button>
        </div>

      </div>
    </div>
  );
};
