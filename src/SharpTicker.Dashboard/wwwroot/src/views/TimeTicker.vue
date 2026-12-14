<script lang="ts" setup>
import { onMounted, ref, provide, computed, onUnmounted, nextTick, watch } from 'vue'
import { timeTickerService } from '@/http/services/timeTickerService'
import type { GetTimeTickerResponse } from '@/http/services/types/timeTickerService.types'
import { Status } from '@/http/services/types/base/baseHttpResponse.types'
import { buildStatusChartOption, buildStatusTimeSeries } from '@/utilities/statusTimeSeries'
import { tickerService } from '@/http/services/tickerService'
import { useDialog } from '@/composables/useDialog'
import { ConfirmDialogProps } from '@/components/common/ConfirmDialog.vue'
import ChainJobsModal from '@/components/ChainJobsModal.vue'
import TickerNotificationHub, { methodName } from '@/hub/tickerNotificationHub'
import { formatDate } from '@/utilities/dateTimeParser'
import { buildRunAgainRequest } from '@/utilities/runAgain'
import { useConnectionStore } from '@/stores/connectionStore'
import { useTimeZoneStore } from '@/stores/timeZoneStore'
import PaginationFooter from '@/components/PaginationFooter.vue'
import RowActionsMenu from '@/components/common/RowActionsMenu.vue'
import { timeTickerMenuActions } from '@/utilities/rowActions'
import { useAlert } from '@/composables/useAlert'
import { useRoute, useRouter } from 'vue-router'
import TimeTickerDetailPanel from '@/components/timetickerComponents/TimeTickerDetailPanel.vue'
import { findPath } from '@/utilities/chainFlow'
import TimeWindowPicker from '@/components/common/TimeWindowPicker.vue'
import { isWindowSet, windowRange, type TimeWindow } from '@/utilities/timeWindow'
import { useDisplay } from 'vuetify'
import {
  columnsBesidePanel,
  findJob,
  jobIdFromQuery,
  PANEL_BESIDE_LIST_MIN_WIDTH,
  queryWithJob,
  queryWithStatus,
  statusFromQuery,
} from '@/utilities/jobDetail'
import VChart, { THEME_KEY } from 'vue-echarts'
import { runInitialLoad } from '@/utilities/initialLoad'
import { countFailedBelow, isPartiallyDone } from '@/utilities/partialOutcome'
import { createZoneReloadGate } from '@/utilities/zoneReloadGate'
import '@/utilities/echartsSetup'
import type { GetTimeTickerGraphDataRangeResponse } from '@/http/services/types/timeTickerService.types'

// Use paginated service instead of regular one
const getTimeTickersPaginated = timeTickerService.getTimeTickersPaginated()
const deleteTimeTicker = timeTickerService.deleteTimeTicker()
const deleteTimeTickersBatch = timeTickerService.deleteTimeTickersBatch()
const requestCancelTicker = tickerService.requestCancel()
const addTimeTicker = timeTickerService.addTimeTicker()
const getTickerRequest = tickerService.getRequestData()
const getTimeTickersGraphDataRange = timeTickerService.getTimeTickersGraphDataRange()
const getTimeTickersGraphData = timeTickerService.getTimeTickersGraphData()

// Pagination state
const currentPage = ref(1)
const pageSize = ref(20)
const totalCount = ref(0)

const crudTimeTickerDialog = useDialog<
  GetTimeTickerResponse & { isFromDuplicate: boolean }
>().withComponent(
  () => import('@/components/timetickerComponents/CRUDTimeTickerDialogComponent.vue'),
)

const confirmDialog = useDialog<ConfirmDialogProps & { id: string }>().withComponent(
  () => import('@/components/common/ConfirmDialog.vue'),
)

const tickerRequestDialog = useDialog<{ id: string }>().withComponent(
  () => import('@/components/common/TickerRequestDialog.vue'),
)

const exceptionDialog = useDialog<ConfirmDialogProps>().withComponent(
  () => import('@/components/common/ConfirmDialog.vue'),
)

const bulkDeleteDialog = useDialog<ConfirmDialogProps>().withComponent(
  () => import('@/components/common/ConfirmDialog.vue'),
)

const requestMatchType = ref(new Map<string, number>())
const crudTimeTickerDialogRef = ref(null)

// Chain Jobs Modal
const chainJobsModal = ref({
  isOpen: false,
})

const expandedParents = ref(new Set<string>())
// Server-side filters: input is staged, only the active term is sent to the API.
const filterSearchInput = ref<string | null>('')
const filterSearchActive = ref('')
// The status filter starts from the page address (?status=), so a link from the home page opens the list filtered.
const filterStatus = ref<string | null>(statusFromQuery(useRoute().query.status))
// The planned-time window of the list; a ready range is counted from the moment the list loads.
const timeWindow = ref<TimeWindow>({ key: 'any' })
const setWindow = async (value: TimeWindow) => {
  timeWindow.value = value
  currentPage.value = 1
  clearSelection()
  await loadPageData()
}
// The address follows the filter, so a reload or Back shows the same list.
const showStatusInAddress = () => {
  const current = statusFromQuery(route.query.status)
  if (current !== filterStatus.value) router.replace({ query: queryWithStatus(route.query, filterStatus.value) })
}

const selectedItems = ref(new Set<string>())

// Chart related state
const activeChart = ref<'line' | 'pie'>('line')
const chartLoading = ref(false)
const chartKey = ref(0)
const chartData = ref({
  xAxisData: [] as string[],
  series: [] as any[],
  legendData: [] as string[],
  hasData: true,
  title: 'Job statuses for all Time Tickers',
})
const pieChartData = ref<any[]>([])
const pieChartKey = ref(0)

// Provide theme for charts
provide(THEME_KEY, 'dark')

const timeZoneStore = useTimeZoneStore()

// Adds a new ticker with the same function, request, retries and description, to run right away.
// A time ticker runs once, so running it again is a new row.
const { showSuccess } = useAlert()
const runningAgain = ref(new Set<string>())

const runAgain = async (item: GetTimeTickerResponse) => {
  if (runningAgain.value.has(item.id)) return
  runningAgain.value.add(item.id)
  try {
    const stored = await getTickerRequest.requestAsync(item.id, 1)
    await addTimeTicker.requestAsync(
      buildRunAgainRequest(item, stored?.result),
      timeZoneStore.schedulerTimeZone || timeZoneStore.effectiveTimeZone,
    )
    showSuccess('A new time ticker was added with the same function and request.')
    await loadPageData()
  } finally {
    runningAgain.value.delete(item.id)
  }
}

// The charts are built after the table has painted, so the table is what appears first
const chartsReady = ref(false)

const zoneGate = createZoneReloadGate(
  () => timeZoneStore.whenSchedulerTimeZoneKnown(),
  () => timeZoneStore.effectiveTimeZone,
)
let pageActive = true

onMounted(() => {
  const connectionStore = useConnectionStore()

  // The dates are formatted with the time zone in use when they arrive, so the first load waits until that zone is
  // final; the watcher below then ignores the change that made it final. See utilities/zoneReloadGate.ts.
  const withZone = zoneGate.firstLoad

  // The table, the chart data and the connection start together; see utilities/initialLoad.ts
  runInitialLoad({
    connect: async () => {
      if (!connectionStore.isInitialized) {
        await connectionStore.initializeConnectionWithRetry()
      }
    },
    loadTable: withZone(loadPageData),
    loadCharts: [withZone(() => loadTimeSeriesChartData(-3, 3)), withZone(loadPieChartData)],
    showCharts: () => {
      chartsReady.value = true
    },
    attachListeners: addHubListeners,
    isActive: () => pageActive,
  })
})

// Reload data when display timezone changes
watch(
  () => timeZoneStore.effectiveTimeZone,
  async (zone) => {
    if (!zoneGate.shouldReload(zone)) return
    try {
      await loadPageData()
      await loadTimeSeriesChartData(-3, 3)
      await loadPieChartData()
    } catch {
      // ignore errors on timezone-driven refresh
    }
  }
)

onUnmounted(() => {
  pageActive = false
  TickerNotificationHub.stopReceiver(methodName.onReceiveAddTimeTicker)
  TickerNotificationHub.stopReceiver(methodName.onReceiveUpdateTimeTicker)
  TickerNotificationHub.stopReceiver(methodName.onReceiveDeleteTimeTicker)
  TickerNotificationHub.stopReceiver(methodName.onReceiveAddTimeTickersBatch)
})

// Load page data with pagination
const loadPageData = async () => {
  try {
    const response = await getTimeTickersPaginated.requestAsync(
      currentPage.value,
      pageSize.value,
      filterStatus.value ?? undefined,
      filterSearchActive.value || undefined,
      windowRange(timeWindow.value),
    )
    if (response) {
      totalCount.value = response.totalCount || 0
      // A reload (a live update, a delete elsewhere) can move a selected row off this page or remove it: keep only
      // the selected rows that are still shown.
      const shown = new Set((response.items || []).map((item) => item.id as string))
      const kept = [...selectedItems.value].filter((id) => shown.has(id))
      if (kept.length !== selectedItems.value.size) selectedItems.value = new Set(kept)
    }
  } catch (error) {
    console.error('Failed to load paginated data:', error)
  }
}

// Handle page change. The selection belongs to the rows on screen: it is cleared when the operator shows other
// rows, and a reload keeps only the selected rows that are still shown.
const handlePageChange = async (page: number) => {
  currentPage.value = page
  clearSelection()
  await loadPageData()
}

// Handle page size change
const handlePageSizeChange = async (size: number) => {
  pageSize.value = size
  currentPage.value = 1  // Reset to first page when changing page size
  clearSelection()
  await loadPageData()
}

const applyFilters = async () => {
  showStatusInAddress()
  filterSearchActive.value = (filterSearchInput.value ?? '').trim()
  currentPage.value = 1
  clearSelection()
  await loadPageData()
}

// Auto-apply only when the input transitions to empty so the visible field
// can never disagree with the term currently sent to the API.
watch(filterSearchInput, (next, prev) => {
  const wasEmpty = !(prev ?? '').trim()
  const isEmpty = !(next ?? '').trim()
  if (!wasEmpty && isEmpty && filterSearchActive.value !== '') {
    applyFilters()
  }
})

const clearFilters = async () => {
  filterSearchInput.value = ''
  filterSearchActive.value = ''
  filterStatus.value = null
  timeWindow.value = { key: 'any' }
  showStatusInAddress()
  currentPage.value = 1
  clearSelection()
  await loadPageData()
}

// Mirrors the TickerStatus enum order.
const statusFilterOptions = [
  { value: null, title: 'All statuses' },
  { value: 'Idle', title: 'Idle' },
  { value: 'Queued', title: 'Queued' },
  { value: 'InProgress', title: 'In Progress' },
  { value: 'Done', title: 'Done' },
  { value: 'DueDone', title: 'Due Done' },
  { value: 'Failed', title: 'Failed' },
  { value: 'Cancelled', title: 'Cancelled' },
  { value: 'Skipped', title: 'Skipped' },
]

// Chart data loading functions
const loadTimeSeriesChartData = async (min: number, max: number) => {
  try {
    chartLoading.value = true
    const res = await getTimeTickersGraphDataRange.requestAsync(min, max)
    processTimeSeriesData(res)
  } catch (error: any) {
    if (error?.name === 'CanceledError' || error?.code === 'ERR_CANCELED') {
      return
    }
    console.error('Failed to load time series chart data:', error)
  } finally {
    chartLoading.value = false
  }
}

const loadPieChartData = async () => {
  try {
    const res = await getTimeTickersGraphData.requestAsync()
    processPieChartData(res)
  } catch (error: any) {
    if (error?.name === 'CanceledError' || error?.code === 'ERR_CANCELED') {
      return
    }
    console.error('Failed to load pie chart data:', error)
  }
}

const processTimeSeriesData = (data: GetTimeTickerGraphDataRangeResponse[]) => {
  const built = buildStatusTimeSeries(data, (status) => Status[status] || `Status ${status}`)

  chartData.value = { ...built, title: chartData.value.title }

  chartKey.value++
}

const processPieChartData = (data: any[]) => {
  if (!data || !Array.isArray(data)) {
    pieChartData.value = []
    return
  }

  const statusColors: { [key: number]: string } = {
    0: '#A9A9A9', // Idle - Dark Gray
    1: '#00CED1', // Queued - Dark Turquoise
    2: '#6495ED', // InProgress - Royal Blue
    3: '#32CD32', // Done - Lime Green
    4: '#008000', // DueDone - Green
    5: '#FF0000', // Failed - Red
    6: '#FFD700', // Cancelled - Gold/Yellow
    7: '#BA68C8', // Skipped - Medium Orchid (Purple)
  }

  const chartDataProcessed = data
    .filter(item => item && item.item1 !== undefined && item.item2 !== undefined)
    .sort((a, b) => a.item2 - b.item2)
    .map((item) => {
      const statusName = Status[item.item1] || `Status ${item.item1}`
      const color = statusColors[item.item1] || '#999999' // Default gray if status not found
      return {
        name: `${statusName} (${item.item2})`,
        value: item.item2,
        itemStyle: {
          color: color
        }
      }
    })

  // If no data, add a placeholder
  if (chartDataProcessed.length === 0) {
    chartDataProcessed.push({
      name: 'No Data Available',
      value: 1,
      itemStyle: { color: '#9e9e9e' }
    })
  }

  pieChartData.value = chartDataProcessed
  pieChartKey.value++
}

const addHubListeners = async () => {
  // Debounce utility for view refreshes
  function debounce<T extends (...args: any[]) => void>(fn: T, delay: number): T {
    let timeout: ReturnType<typeof setTimeout>
    return ((...args: any[]) => {
      clearTimeout(timeout)
      timeout = setTimeout(() => fn(...args), delay)
    }) as T
  }

  const debouncedRefresh = debounce(() => {
    loadPageData()
    loadPieChartData()
  }, 200)

  TickerNotificationHub.onReceiveAddTimeTicker<GetTimeTickerResponse>(() => {
    debouncedRefresh()
  })

  TickerNotificationHub.onReceiveUpdateTimeTicker<void>(() => {
    debouncedRefresh()
  })

  TickerNotificationHub.onReceiveDeleteTimeTicker<string>((id) => {
    // Reload current page when item is deleted
    loadPageData()
    // Update charts
    loadPieChartData()
  })

  // Batch insert notification: just refresh current view and charts once
  TickerNotificationHub.onReceiveAddTimeTickersBatch(() => {
    loadPageData()
    loadTimeSeriesChartData(-3, 3)
    loadPieChartData()
  })
}

// Chart configurations
const lineChartOption = computed(() => buildStatusChartOption(chartData.value, chartData.value.title))

const pieChartOption = computed(() => ({
  backgroundColor: 'transparent',
  title: {
    text: 'Status Distribution',
    subtext: 'Current Overview',
    left: 'center',
    top: '2%',
    textStyle: {
      color: '#e0e0e0',
      fontSize: 14,
      fontWeight: 600,
    },
    subtextStyle: {
      color: '#9e9e9e',
      fontSize: 11,
    },
  },
  tooltip: {
    trigger: 'item',
    formatter: '{b}: {c} ({d}%)',
    backgroundColor: 'rgba(42, 42, 42, 0.95)',
    borderColor: '#666',
    borderWidth: 1,
  },
  legend: {
    orient: 'vertical',
    right: '8%',
    top: 'center',
    textStyle: {
      color: '#bdbdbd',
      fontSize: 11,
    },
  },
  series: [
    {
      name: 'Status',
      type: 'pie',
      radius: ['40%', '70%'],
      center: ['35%', '50%'],
      avoidLabelOverlap: false,
      itemStyle: {
        borderRadius: 10,
        borderColor: 'rgba(30, 30, 30, 0.8)',
        borderWidth: 2,
      },
      label: {
        show: false,
        position: 'center',
      },
      emphasis: {
        label: {
          show: true,
          fontSize: 16,
          fontWeight: 'bold',
          color: '#fff',
        },
        itemStyle: {
          shadowBlur: 10,
          shadowOffsetX: 0,
          shadowColor: 'rgba(0, 0, 0, 0.5)',
        },
      },
      labelLine: {
        show: false,
      },
      data: pieChartData.value,
    },
  ],
  animation: true,
  animationDuration: 1000,
  animationEasing: 'cubicOut' as const,
}))

// Process data to create tree table structure with proper hierarchy
const processedTableData = computed(() => {
  const paginatedData = getTimeTickersPaginated.response.value
  const rawData = paginatedData?.items || []
  const result: any[] = []

  // Recursive function to build tree structure with proper indentation
  const buildTreeData = (items: any[], depth: number = 0, parentPath: string = '') => {
    items.forEach((item, index) => {
      const currentPath = parentPath ? `${parentPath}.${index}` : `${index}`
      const hasChildren = item.children && item.children.length > 0
      const isExpanded = expandedParents.value.has(item.id)

      // Add the current item with tree metadata
      const treeItem = {
        ...item,
        // Tree structure properties
        depth: depth,
        isParent: hasChildren,
        isChild: depth > 0,
        isExpanded: isExpanded,
        hasChildren: hasChildren,
        childrenCount: item.children?.length || 0,
        treePath: currentPath,
        // Visual properties for tree rendering
        isFirstChild: index === 0,
        isLastChild: index === items.length - 1,
        children: item.children || [],
      }

      result.push(treeItem)

      // If this item is expanded and has children, add them recursively
      if (isExpanded && hasChildren) {
        buildTreeData(item.children, depth + 1, currentPath)
      }
    })
  }

  // Build the tree structure starting from root level
  buildTreeData(rawData, 0)

  return result
})

const headersWithSelection = computed(() => {
  // For now, define headers manually since paginated response might not have headers
  const headers = [
    { title: 'Function', key: 'function', sortable: true, visibility: true, minWidth: '180px' },
    { title: 'Status', key: 'status', sortable: true, visibility: true },
    { title: 'Request Type', key: 'RequestType', sortable: false, visibility: true },
    { title: 'Description', key: 'description', sortable: true, visibility: true },
    { title: 'Execution Time', key: 'executionTimeFormatted', sortable: true, visibility: true, cellProps: { class: 'cell-nowrap' } },
    { title: 'Executed At', key: 'executedAt', sortable: false, visibility: true, cellProps: { class: 'cell-nowrap' } },
    { title: 'Duration', key: 'durationText', sortable: false, visibility: true, align: 'end' as const, cellProps: { class: 'cell-nowrap' } },
    { title: 'Lock Holder', key: 'lockHolder', sortable: false, visibility: true },
    { title: 'Retry Status', key: 'retryIntervals', sortable: false, visibility: true },
    { title: 'Actions', key: 'actions', sortable: false, visibility: true },
  ]
  headers.unshift({
    title: '',
    key: 'selection',
    sortable: false,
    visibility: true,
  })
  headers.push({
    title: '',
    key: 'treeMarker',
    sortable: false,
    visibility: true,
  })
  return columnsBesidePanel(headers, panelBesideList.value)
})

const toggleItemSelection = (itemId: string) => {
  if (selectedItems.value.has(itemId)) {
    selectedItems.value.delete(itemId)
  } else {
    selectedItems.value.add(itemId)
  }
  selectedItems.value = new Set(selectedItems.value)
}

const clearSelection = () => {
  selectedItems.value.clear()
}

const selectAllVisible = () => {
  const ids = processedTableData.value
    .filter((item) => !item.isChild)
    .map((item) => item.id as string)

  selectedItems.value = new Set(ids)
}

// Delete Selected asks first, and says how many time tickers it deletes.
const confirmDeleteSelected = () => {
  const count = selectedItems.value.size
  if (count === 0) return
  const noun = count === 1 ? 'time ticker' : 'time tickers'
  bulkDeleteDialog.open({
    ...new ConfirmDialogProps(),
    title: `Delete ${count} ${noun}?`,
    text: `The ${count} selected ${noun} on this page will be deleted. This cannot be undone.`,
    confirmText: `Delete ${count}`,
  })
}

const onConfirmDeleteSelected = async () => {
  bulkDeleteDialog.close()
  await deleteSelected()
}

const deleteSelected = async () => {
  if (selectedItems.value.size === 0) return

  // Taken and cleared before the request, so a second click while it runs sends nothing; put back if it fails.
  const ids = Array.from(selectedItems.value)
  clearSelection()
  try {
    try {
      await deleteTimeTickersBatch.requestAsync(ids)
    } catch (error) {
      selectedItems.value = new Set(ids)
      throw error
    }
    await loadPageData()
    await loadPieChartData()
  } catch (error) {
    console.error('Failed to delete selected time tickers:', error)
  }
}

// Chain Jobs Modal Methods
const openChainJobsModal = () => {
  chainJobsModal.value.isOpen = true
}

const onChainJobsCreated = async (result: any) => {
  console.log('Chain jobs created successfully!', result)
  await loadPageData()
}

const toggleParentExpansion = (parentId: string) => {
  if (expandedParents.value.has(parentId)) {
    expandedParents.value.delete(parentId)
  } else {
    expandedParents.value.add(parentId)
  }
  // Trigger reactivity
  expandedParents.value = new Set(expandedParents.value)
}

// Enhanced tree navigation functions
const expandAll = () => {
  const allParentIds = processedTableData.value
    .filter((item) => item.hasChildren)
    .map((item) => item.id)

  expandedParents.value = new Set(allParentIds)
}

const collapseAll = () => {
  expandedParents.value.clear()
  expandedParents.value = new Set()
}

const expandToLevel = (maxDepth: number) => {
  const parentsToExpand = processedTableData.value
    .filter((item) => item.hasChildren && item.depth < maxDepth)
    .map((item) => item.id)

  expandedParents.value = new Set(parentsToExpand)
}

// Row props function to style rows based on tree depth and type
const getRowProps = (item: any) => {
  const classes = []
  const styles: any = {}

  classes.push('tree-leaf-row')
  classes.push('tree-root-row')
  if (item.id === openJobId.value) classes.push('row-open')

  return {
    class: classes.join(' '),
    style: styles,
  }
}

// Enhanced tree table helper functions
const getTreeIcon = (item: any) => {
  // Parent nodes - folder icons
  if (item.depth === 0) {
    return item.isExpanded ? 'mdi-folder-open-outline' : 'mdi-folder-outline'
  } else {
    return item.isExpanded ? 'mdi-folder-multiple-outline' : 'mdi-folder-multiple'
  }
}

const getTreeIconColor = (item: any) => {
  // Parent nodes - different colors by depth
  if (item.depth === 0) {
    return 'amber'
  } else if (item.depth === 1) {
    return 'blue'
  } else {
    return 'purple'
  }
}

const closeCrudTimeTickerDialog = () => {
  crudTimeTickerDialog.close()
}

const hasStatus = (statusItem: string | number, statusEnum: Status) => {
  return statusItem == Status[statusEnum]
}

const pushRequestMatchType = (matchType: number) => {
  requestMatchType.value.set(tickerRequestDialog.propData.id, matchType)
}

const getRequestMatchType = computed(() => {
  return Array.from(requestMatchType.value.entries()).map((item, index) => {
    if (item[1] == 0)
      return { id: item[0], icon: 'mdi-delete-alert', color: '#212121', class: 'grey-badge' }
    else if (item[1] == 1)
      return { id: item[0], icon: 'mdi-check-decagram', color: '#212121', class: 'blue-badge' }
    else if (item[1] == 2)
      return { id: item[0], icon: 'mdi-alert-decagram', color: '#212121', class: 'red-badge' }
  })
})

// Get the actual hex color for a status
// A chain that ended Done but has a failed or cancelled job below it reads PartiallyDone, in amber. See utilities/partialOutcome.ts.
const chipColor = (item: { status: string | number; children?: any[] | null }) =>
  isPartiallyDone(item) ? '#FFB300' : getStatusHexColor(item.status)

const partialHint = (item: { children?: any[] | null }) => {
  const failed = countFailedBelow(item)
  return `Done, but ${failed} ${failed === 1 ? 'job' : 'jobs'} below it failed or ${failed === 1 ? 'was' : 'were'} cancelled`
}

const getStatusHexColor = (status: string | number) => {
  // Convert numeric status to string name
  const statusStr = typeof status === 'number' ? Status[status] : status
  
  switch (statusStr) {
    case 'Done':
      return '#32CD32' // Lime Green
    case 'DueDone':
      return '#008000' // Green
    case 'InProgress':
      return '#6495ED' // Royal Blue
    case 'Queued':
      return '#00CED1' // Dark Turquoise
    case 'Idle':
      return '#A9A9A9' // Dark Gray
    case 'Failed':
      return '#FF0000' // Red
    case 'Cancelled':
      return '#FFD700' // Gold/Yellow
    case 'Skipped':
      return '#BA68C8' // Medium Orchid (Purple)
    default:
      return '#808080' // Default gray
  }
}

const refreshData = async () => {
  await loadPageData()
}

const getRetryIntervalsArray = (retryIntervals: string[] | string | null): string[] => {
  if (!retryIntervals) return []
  if (Array.isArray(retryIntervals)) return retryIntervals
  if (typeof retryIntervals === 'string') return [retryIntervals]
  return []
}

const getDisplayIntervals = (item: any) => {
  const intervals = getRetryIntervalsArray(item.retryIntervals)
  if (intervals.length <= 3) {
    // Show all if 3 or fewer
    return intervals.map((value, index) => ({ value, originalIndex: index }))
  }

  const currentRetryIndex = (item.retryCount || 1) - 1
  const isInProgress = item.status === Status[Status.InProgress]

  if (currentRetryIndex < 2) {
    // Current is in first 2, show first 3
    return intervals.slice(0, 3).map((value, index) => ({ value, originalIndex: index }))
  } else if (isInProgress && currentRetryIndex < intervals.length) {
    // Current is active and beyond first 2, show last 2 previous + current
    const prevIndex = currentRetryIndex - 1
    const prevPrevIndex = currentRetryIndex - 2
    return [
      { value: intervals[prevPrevIndex], originalIndex: prevPrevIndex },
      { value: intervals[prevIndex], originalIndex: prevIndex },
      { value: intervals[currentRetryIndex], originalIndex: currentRetryIndex },
    ]
  } else {
    // Default: show first 3
    return intervals.slice(0, 3).map((value, index) => ({ value, originalIndex: index }))
  }
}

const getHiddenCount = (item: any) => {
  const intervals = getRetryIntervalsArray(item.retryIntervals)
  if (intervals.length <= 3) return 0

  const currentRetryIndex = (item.retryCount || 1) - 1
  const isInProgress = item.status === Status[Status.InProgress]

  if (currentRetryIndex >= 2 && isInProgress && currentRetryIndex < intervals.length) {
    // We're showing: [currentRetryIndex-2], [currentRetryIndex-1], [currentRetryIndex]
    // Show count of remaining intervals after the current one
    return intervals.length - currentRetryIndex - 1
  } else {
    // Showing first 3 normally
    return intervals.length - 3
  }
}

const getRetryStatus = (index: number, item: any) => {
  if (!item.retryCount) return 'pending'

  const currentRetryIndex = item.retryCount - 1
  const isInProgress = item.status === Status[Status.InProgress]

  if (index < currentRetryIndex) {
    return 'completed'
  } else if (index === currentRetryIndex && isInProgress) {
    return 'active'
  } else if (index === currentRetryIndex) {
    return 'completed'
  } else {
    return 'pending'
  }
}

// A refused cancel is explained by the alert the HTTP layer shows (the server says why); here the row only gets
// the Force delete entry, so an operator can remove a row that no node runs.
const requestCancel = async (id: string) => {
  try {
    await requestCancelTicker.requestAsync(id)
    showSuccess('Cancel requested. The job stops when it next checks for cancellation.')
  } catch {
    canBeForceDeleted.value.push(id)
  }
}

const onRowAction = (key: string, item: GetTimeTickerResponse) => {
  if (key === 'cancel') void requestCancel(item.id)
  else if (key === 'delete') confirmDialog.open({ id: item.id })
}

const onSubmitConfirmDialog = async () => {
  confirmDialog.close()
  const id = confirmDialog.propData?.id
  if (!id) return
  await deleteTimeTicker.requestAsync(id)
  // The deleted job is gone: its panel closes instead of saying it is not in the list.
  if (openJobId.value === id) closeJob()
}

// The detail panel shows the job whose id is in the page address (?id=), so the back button closes it and the address
// can be shared. The job is read from the rows on screen, so live updates of the list update the panel too.
const route = useRoute()
const router = useRouter()
const openJobId = computed(() => jobIdFromQuery(route.query.id))
const openFound = computed(() => findJob(getTimeTickersPaginated.response.value?.items, openJobId.value))
// The first job of the open job's chain, so the panel can draw the whole chain around it.
const openChainRoot = computed(() => findPath(getTimeTickersPaginated.response.value?.items, openJobId.value)?.[0] ?? null)
const { width: windowWidth } = useDisplay()
const panelBesideList = computed(() => openJobId.value !== null && windowWidth.value >= PANEL_BESIDE_LIST_MIN_WIDTH)

const openJob = (id: string) => {
  const query = queryWithJob(route.query, id)
  // Opening from the list adds a history entry (Back closes the panel); moving inside the panel replaces it.
  if (openJobId.value) router.replace({ query })
  else router.push({ query })
}
const closeJob = () => {
  if (openJobId.value) router.replace({ query: queryWithJob(route.query, null) })
}

// A click anywhere on a row opens its details, except on the controls the row already has.
const onRowClick = (event: Event, row: { item: GetTimeTickerResponse }) => {
  const target = event.target as HTMLElement | null
  if (target?.closest('button, a, input, .v-selection-control, .v-chip, .blue-underline, .action-buttons-container')) return
  openJob(row.item.id)
}

const statusLabel = (item: GetTimeTickerResponse) =>
  isPartiallyDone(item) ? 'PartiallyDone' : typeof item.status === 'number' ? Status[item.status] : item.status

const panelEdit = (duplicate: boolean) => {
  const job = openFound.value?.job
  if (!job) return
  crudTimeTickerDialog.open({
    ...job,
    executionTime: job.executionTime,
    isFromDuplicate: duplicate,
  } as Parameters<typeof crudTimeTickerDialog.open>[0])
}

const canBeForceDeleted = ref<string[]>([])
</script>

<template>
  <div class="time-ticker-dashboard">
    <!-- Content Section -->
    <div class="dashboard-content">
      <!-- Operations Table Section -->
      <div class="table-section">
        <div class="section-header">
          <h2 class="section-title">
            <v-icon class="section-icon" color="primary">mdi-table</v-icon>
            Time Tickers
          </h2>
          <div class="table-controls">
            <!-- Primary Actions Group -->
            <div class="primary-actions">
              <div class="action-group">
                <button
                  class="premium-action-btn primary-action"
                  @click="
                    crudTimeTickerDialog.open({
                      ...({} as GetTimeTickerResponse),
                      isFromDuplicate: true,
                    })
                  "
                >
                  <div class="btn-icon">
                    <v-icon size="18">mdi-plus</v-icon>
                  </div>
                  <span class="btn-text">Add Ticker</span>
                </button>

                <button class="premium-action-btn tertiary-action" @click="openChainJobsModal()">
                  <div class="btn-icon">
                    <v-icon size="18">mdi-family-tree</v-icon>
                  </div>
                  <span class="btn-text">Chain Jobs</span>
                </button>
              </div>
            </div>

            <!-- Tree Navigation Controls -->
            <div class="tree-controls">
              <v-btn-group variant="outlined" density="compact" class="tree-nav-group">
                <v-btn
                  @click="expandAll"
                  size="small"
                  prepend-icon="mdi-unfold-more-horizontal"
                  class="tree-nav-btn"
                >
                  Expand All
                </v-btn>
                <v-btn
                  @click="collapseAll"
                  size="small"
                  prepend-icon="mdi-unfold-less-horizontal"
                  class="tree-nav-btn"
                >
                  Collapse All
                </v-btn>
                <v-menu>
                  <template v-slot:activator="{ props }">
                    <v-btn
                      v-bind="props"
                      size="small"
                      append-icon="mdi-chevron-down"
                      class="tree-nav-btn"
                    >
                      Expand to Level
                    </v-btn>
                  </template>
                  <v-list density="compact">
                    <v-list-item @click="expandToLevel(1)" class="tree-level-item">
                      <template v-slot:prepend>
                        <v-icon>mdi-numeric-1-box</v-icon>
                      </template>
                      <v-list-item-title>Level 1</v-list-item-title>
                    </v-list-item>
                    <v-list-item @click="expandToLevel(2)" class="tree-level-item">
                      <template v-slot:prepend>
                        <v-icon>mdi-numeric-2-box</v-icon>
                      </template>
                      <v-list-item-title>Level 2</v-list-item-title>
                    </v-list-item>
                    <v-list-item @click="expandToLevel(3)" class="tree-level-item">
                      <template v-slot:prepend>
                        <v-icon>mdi-numeric-3-box</v-icon>
                      </template>
                      <v-list-item-title>Level 3</v-list-item-title>
                    </v-list-item>
                  </v-list>
                </v-menu>
              </v-btn-group>
            </div>

            <!-- Search and Info Group -->
            <div class="search-info-group">
              <v-text-field
                v-model="filterSearchInput"
                prepend-inner-icon="mdi-magnify"
                label="Search Function / Error..."
                variant="outlined"
                density="compact"
                hide-details
                clearable
                style="width: 240px"
                class="search-field"
                @keyup.enter="applyFilters"
              ></v-text-field>

              <v-select
                v-model="filterStatus"
                :items="statusFilterOptions"
                item-title="title"
                item-value="value"
                label="Status"
                variant="outlined"
                density="compact"
                hide-details
                style="width: 160px"
                @update:modelValue="applyFilters"
              ></v-select>

              <TimeWindowPicker :model-value="timeWindow" @update:model-value="setWindow" />

              <v-btn
                size="small"
                variant="tonal"
                color="primary"
                prepend-icon="mdi-magnify"
                :disabled="getTimeTickersPaginated.loader.value"
                @click="applyFilters"
              >
                Search
              </v-btn>

              <v-btn
                v-if="filterSearchActive || filterStatus || isWindowSet(timeWindow)"
                size="small"
                variant="text"
                prepend-icon="mdi-close"
                :disabled="getTimeTickersPaginated.loader.value"
                @click="clearFilters"
              >
                Clear
              </v-btn>

              <v-chip
                :color="getTimeTickersPaginated.loader.value ? 'warning' : 'success'"
                variant="tonal"
                size="small"
                class="status-chip"
              >
                <v-icon size="small" class="mr-1">
                  {{ getTimeTickersPaginated.loader.value ? 'mdi-loading' : 'mdi-check' }}
                </v-icon>
                {{
                  getTimeTickersPaginated.loader.value ? 'Loading...' : `${totalCount} total items`
                }}
              </v-chip>
            </div>

            <!-- Utility Actions Group -->
            <div class="utility-actions">
              <v-btn
                v-if="processedTableData.length > 0"
                size="small"
                color="grey"
                variant="text"
                prepend-icon="mdi-select-all"
                class="utility-btn"
                @click="selectAllVisible"
              >
                Select All
              </v-btn>

              <v-btn
                icon
                size="small"
                variant="text"
                color="primary"
                @click="refreshData"
                class="refresh-btn utility-btn"
              >
                <v-icon>mdi-refresh</v-icon>
              </v-btn>

              <v-btn
                v-if="selectedItems.size > 0"
                size="small"
                color="error"
                variant="text"
                prepend-icon="mdi-trash-can"
                class="utility-btn"
                @click="confirmDeleteSelected"
              >
                Delete Selected ({{ selectedItems.size }})
              </v-btn>

              <v-btn
                v-if="selectedItems.size > 0"
                size="small"
                color="grey"
                variant="text"
                prepend-icon="mdi-close"
                class="clear-btn utility-btn"
                @click="clearSelection"
              >
                Clear
              </v-btn>
            </div>
          </div>
        </div>

        <div class="table-container">
          <v-data-table
            density="compact"
            :row-props="getRowProps"
            :headers="headersWithSelection"
            :loading="getTimeTickersPaginated.loader.value"
            :items="processedTableData"
            item-value="Id"
            :items-per-page="-1"
            class="enhanced-table dense-table"
            hide-default-footer
            :item-height="32"
            @click:row="onRowClick"
          >
            <!-- Selection Column -->
            <template v-slot:item.selection="{ item }">
              <v-checkbox
                v-if="!item.isChild"
                :model-value="selectedItems.has(item.id)"
                @update:model-value="toggleItemSelection(item.id)"
                color="primary"
                density="compact"
                hide-details
                class="selection-checkbox"
              />
            </template>

            <template v-slot:item.function="{ item }">
              <div class="tree-cell" :style="{ paddingLeft: item.depth * 28 + 'px' }">
                <!-- Tree Structure with improved lines -->
                <div class="tree-structure" v-if="item.depth > 0">
                  <svg class="tree-svg" :width="item.depth * 28" height="32">
                    <!-- Draw vertical lines for each parent level -->
                    <line
                      v-for="level in item.depth"
                      :key="`v-${level}`"
                      :x1="(level - 1) * 28 + 14"
                      :x2="(level - 1) * 28 + 14"
                      :y1="0"
                      :y2="item.isLastChild && level === item.depth ? 16 : 32"
                      stroke="rgba(100, 181, 246, 0.4)"
                      stroke-width="1"
                      stroke-dasharray="2,2"
                    />
                    <!-- Draw horizontal connector line -->
                    <line
                      :x1="(item.depth - 1) * 28 + 14"
                      :x2="(item.depth - 1) * 28 + 26"
                      :y1="16"
                      :y2="16"
                      stroke="rgba(100, 181, 246, 0.4)"
                      stroke-width="1"
                      stroke-dasharray="2,2"
                    />
                  </svg>
                </div>

                <div class="tree-content d-flex align-center">
                  <!-- Expand/Collapse Button with animation -->
                  <v-btn
                    v-if="item.hasChildren"
                    :icon="item.isExpanded ? 'mdi-chevron-down' : 'mdi-chevron-right'"
                    size="x-small"
                    variant="text"
                    @click="toggleParentExpansion(item.id)"
                    class="tree-expand-btn"
                    color="primary"
                    density="compact"
                  >
                  </v-btn>

                  <!-- Placeholder for alignment when no expand button -->
                  <div v-else class="tree-expand-placeholder"></div>

                  <!-- Tree Node Icon with children count -->
                  <div class="tree-icon-wrapper" v-if="item.hasChildren">
                    <v-icon
                      :icon="getTreeIcon(item)"
                      size="small"
                      :color="getTreeIconColor(item)"
                      class="tree-icon"
                    ></v-icon>
                  </div>

                  <!-- Function Name with improved typography -->
                  <div class="function-content">
                    <button
                      type="button"
                      class="function-name function-open"
                      :data-job-id="item.id"
                      :aria-label="`Show the details of ${item.function}`"
                      :aria-expanded="openJobId === item.id"
                      @click.stop="openJob(item.id)"
                    >
                      {{ item.function }}
                    </button>
                  </div>
                </div>
              </div>
            </template>

            <template v-slot:item.status="{ item }">
              <div class="d-flex align-center">
                <v-chip
                  :style="{ 
                    backgroundColor: chipColor(item) + '20', 
                    color: chipColor(item) + ' !important', 
                    borderColor: chipColor(item),
                    border: '1px solid ' + chipColor(item)
                  }"
                  size="x-small"
                  class="status-chip"
                  :title="isPartiallyDone(item) ? partialHint(item) : undefined"
                  @click="
                        hasStatus(item.status, Status.Failed) || hasStatus(item.status, Status.Skipped)
                      ? exceptionDialog.open({
                          ...new ConfirmDialogProps(),
                          title: hasStatus(item.status, Status.Skipped) ? 'Skipped Reason' : 'Exception Details',
                          text: hasStatus(item.status, Status.Skipped) ? item.skippedReason! : item.exceptionMessage!,
                          showConfirm: false,
                          maxWidth: '900',
                          icon: hasStatus(item.status, Status.Failed) ? 'mdi-bug-outline' : 'mdi-information-outline',
                          isException: hasStatus(item.status, Status.Skipped)? false : true,
                        })
                      : null
                  "
                >
                  <v-icon size="x-small" class="mr-1" v-if="hasStatus(item.status, Status.Failed)">
                    mdi-bug-outline
                  </v-icon>
                  <v-icon size="x-small" class="mr-1" v-else-if="isPartiallyDone(item)"> mdi-alert-circle-check-outline </v-icon>
                  <v-icon size="x-small" class="mr-1" v-else-if="hasStatus(item.status, Status.Done) || hasStatus(item.status, Status.DueDone)"> mdi-check-circle </v-icon>
                  <v-icon size="x-small" class="mr-1" v-else-if="hasStatus(item.status, Status.Skipped)"> mdi-debug-step-over </v-icon>
                  <span class="font-weight-medium text-caption">{{ isPartiallyDone(item) ? 'PartiallyDone' : item.status }}</span>
                </v-chip>
              </div>
            </template>
            <template v-slot:item.RequestType="{ item }">
              <v-badge
                v-bind="
                  getRequestMatchType.find((y) => y!.id == item.id) ?? {
                    icon: 'mdi-cursor-default-click-outline',
                    color: '#212121',
                    style: '{color: #212121}',
                  }
                "
                class="custom-icon"
              >
                <p
                  class="blue-underline mr-2 text-caption"
                  @click="tickerRequestDialog.open({ id: item.id })"
                >
                  {{ item.requestType }}
                </p>
              </v-badge>
            </template>

            <!-- A running job has no time yet, so it shows the moving dots; a job that never ran shows a dash -->
            <template v-slot:item.executedAt="{ item }">
              <div
                v-if="hasStatus(item.status, Status.InProgress)"
                class="snippet"
                data-title="dot-carousel"
              >
                <div class="stage">
                  <div class="dot-carousel"></div>
                </div>
              </div>
              <span v-else class="text-caption" :title="item.executedAgo || undefined">{{ item.executedAt || '—' }}</span>
            </template>

            <template v-slot:item.durationText="{ item }">
              <span class="text-caption">{{ hasStatus(item.status, Status.InProgress) ? '—' : item.durationText || '—' }}</span>
            </template>

            <template v-slot:item.retryIntervals="{ item }">
              <div class="retry-display" v-if="getRetryIntervalsArray(item.retryIntervals)?.length || (item.retries && item.retries > 0)">
                <div class="retry-header" v-if="item.retries > 0">
                  <span class="retry-count-label">Attempt {{ item.retryCount || 0 }}/{{ item.retries }}</span>
                </div>
                <span class="retry-sequence" v-if="getRetryIntervalsArray(item.retryIntervals)?.length">
                  <template v-for="(interval, index) in getDisplayIntervals(item)" :key="index">
                    <span class="retry-item" :class="getRetryStatus(interval.originalIndex, item)"
                      :title="`Retry ${interval.originalIndex + 1}: waits ${interval.value} after the previous attempt (${getRetryStatus(interval.originalIndex, item) === 'active' ? 'running now' : getRetryStatus(interval.originalIndex, item) === 'completed' ? 'done' : 'not reached'})`"
                      >{{ interval.originalIndex + 1 }}:{{ interval.value }}</span
                    >
                  </template>
                  <span v-if="getHiddenCount(item) > 0" class="retry-more">
                    +{{ getHiddenCount(item) }}
                  </span>
                </span>
                <span v-else class="no-intervals">(Default: 30s)</span>
              </div>
              <span v-else class="no-retries">—</span>
            </template>

            <template v-slot:item.lockHolder="{ item }">
              <span
                class="text-caption"
                :title="item.lockHolder ? `Locked At: ${formatDate(item.lockedAt, true, timeZoneStore.effectiveTimeZone)}` : undefined"
                >{{ item.lockHolder }}</span
              >
            </template>

            <template v-slot:item.actions="{ item }">
              <div class="action-buttons-container">
                <!-- Edit (not started yet) or Duplicate -->
                <div
                  class="action-btn-wrapper"
                  :title="hasStatus(item.status, Status.Queued) || hasStatus(item.status, Status.Idle) ? 'Edit' : 'Duplicate'"
                >
                  <button
                    v-if="hasStatus(item.status, Status.Queued) || hasStatus(item.status, Status.Idle)"
                    @click="
                      crudTimeTickerDialog.open({
                        ...item,
                        executionTime: item.executionTime,
                        isFromDuplicate: false,
                      })
                    "
                    class="modern-action-btn edit-btn"
                    aria-label="Edit"
                  >
                    <v-icon size="16">mdi-pencil</v-icon>
                  </button>
                  <button
                    v-else
                    @click="
                      crudTimeTickerDialog.open({
                        ...item,
                        executionTime: item.executionTime,
                        isFromDuplicate: true,
                      })
                    "
                    class="modern-action-btn duplicate-btn"
                    aria-label="Duplicate"
                  >
                    <v-icon size="16">mdi-content-copy</v-icon>
                  </button>
                </div>

                <!-- Run Again -->
                <div class="action-btn-wrapper" title="Run again">
                  <button
                    @click="runAgain(item)"
                    class="modern-action-btn run-btn"
                    :class="{ busy: runningAgain.has(item.id) }"
                    :disabled="runningAgain.has(item.id)"
                    aria-label="Run again"
                  >
                    <v-icon v-if="runningAgain.has(item.id)" size="16" class="loading-spin">mdi-loading</v-icon>
                    <v-icon v-else size="16">mdi-play-outline</v-icon>
                  </button>
                </div>

                <!-- Cancel and delete live in the menu -->
                <RowActionsMenu
                  :actions="
                    timeTickerMenuActions({
                      isInProgress: hasStatus(item.status, Status.InProgress),
                      canBeForceDeleted: canBeForceDeleted.includes(item.id),
                    })
                  "
                  :label="`More actions for ${item.function}`"
                  @select="(key) => onRowAction(key, item)"
                />
              </div>
            </template>

            <!-- Tree Marker Column -->
            <template v-slot:item.treeMarker="{ item }">
              <div class="tree-marker">
                <svg width="32" height="32" viewBox="0 0 32 32" class="tree-marker-svg">
                  <!-- Mirror the left side tree structure on the right -->
                  <g v-if="item.depth > 0">
                    <!-- Vertical dashed lines for each depth level (mirrored from right) -->
                    <line
                      v-for="level in item.depth"
                      :key="`v-${level}`"
                      :x1="32 - (level - 1) * 6 - 6"
                      :x2="32 - (level - 1) * 6 - 6"
                      :y1="0"
                      :y2="item.isLastChild && level === item.depth ? 16 : 32"
                      stroke="rgba(100, 181, 246, 0.4)"
                      stroke-width="1"
                      stroke-dasharray="2,2"
                    />
                    <!-- Horizontal connector line (mirrored from right) -->
                    <line
                      :x1="32 - (item.depth - 1) * 6 - 6"
                      :x2="32 - (item.depth - 1) * 6 - 18"
                      :y1="16"
                      :y2="16"
                      stroke="rgba(100, 181, 246, 0.4)"
                      stroke-width="1"
                      stroke-dasharray="2,2"
                    />
                    <!-- Dotted path to parent - vertical connection upward with rounded end -->
                    <path
                      :d="`M ${32 - (item.depth - 1) * 6 - 6} 0 L ${32 - (item.depth - 1) * 6 - 6} -6 Q ${32 - (item.depth - 1) * 6 - 6} -8 ${32 - (item.depth - 1) * 6 - 4} -8`"
                      stroke="rgba(100, 181, 246, 0.4)"
                      stroke-width="1"
                      stroke-dasharray="1,1"
                      fill="none"
                      stroke-linecap="round"
                    />

                    <!-- Downward tree structure for child items that have grandchildren (only when expanded) -->
                    <g v-if="item.hasChildren && item.isExpanded">
                      <!-- Vertical dashed line going downward -->
                      <line
                        :x1="32 - item.depth * 6 - 6"
                        :x2="32 - item.depth * 6 - 6"
                        y1="24"
                        y2="32"
                        stroke="rgba(100, 181, 246, 0.4)"
                        stroke-width="1"
                        stroke-dasharray="2,2"
                      />
                      <!-- Horizontal connector line (positioned lower to avoid overlap) -->
                      <line
                        :x1="32 - item.depth * 6 - 6"
                        :x2="32 - item.depth * 6 - 18"
                        y1="24"
                        y2="24"
                        stroke="rgba(100, 181, 246, 0.4)"
                        stroke-width="1"
                        stroke-dasharray="2,2"
                      />
                      <!-- Dotted path downward with rounded end -->
                      <path
                        :d="`M ${32 - item.depth * 6 - 6} 32 L ${32 - item.depth * 6 - 6} 38 Q ${32 - item.depth * 6 - 6} 40 ${32 - item.depth * 6 - 4} 40`"
                        stroke="rgba(100, 181, 246, 0.4)"
                        stroke-width="1"
                        stroke-dasharray="1,1"
                        fill="none"
                        stroke-linecap="round"
                      />
                    </g>
                  </g>
                  <!-- For root items that have children, show downward tree structure -->
                  <g v-else-if="item.hasChildren">
                    <!-- Vertical dashed line going downward (positioned like depth 1) -->
                    <line
                      x1="26"
                      x2="26"
                      y1="16"
                      y2="32"
                      stroke="rgba(100, 181, 246, 0.4)"
                      stroke-width="1"
                      stroke-dasharray="2,2"
                    />
                    <!-- Horizontal connector line -->
                    <line
                      x1="26"
                      x2="14"
                      y1="16"
                      y2="16"
                      stroke="rgba(100, 181, 246, 0.4)"
                      stroke-width="1"
                      stroke-dasharray="2,2"
                    />
                    <!-- Dotted path downward with rounded end -->
                    <path
                      d="M 26 32 L 26 38 Q 26 40 28 40"
                      stroke="rgba(100, 181, 246, 0.4)"
                      stroke-width="1"
                      stroke-dasharray="1,1"
                      fill="none"
                      stroke-linecap="round"
                    />
                  </g>
                  <!-- No content for items without children -->
                </svg>
              </div>
            </template>
          </v-data-table>
          
          <!-- Custom pagination footer -->
          <PaginationFooter
            :page="currentPage"
            :page-size="pageSize"
            :total-count="totalCount"
            :page-size-options="[10, 20, 50, 100]"
            @update:page="handlePageChange"
            @update:page-size="handlePageSizeChange"
          />
        </div>
      </div>

      <!-- Analytics Section -->
      <div class="content-card analytics-overview">
        <!-- Chart Toggle Switch - Vertical Edge Design -->
        <div class="chart-toggle-vertical">
          <div class="chart-switch-vertical">
            <div class="toggle-label">Charts</div>
            <v-btn
              :color="activeChart === 'line' ? 'primary' : 'default'"
              variant="elevated"
              density="compact"
              class="chart-btn-vertical"
              @click="activeChart = 'line'"
            >
              <v-icon class="mr-1 chart-icon">mdi-chart-line</v-icon>
              <span class="btn-text">Time</span>
            </v-btn>
            <v-btn
              :color="activeChart === 'pie' ? 'primary' : 'default'"
              variant="elevated"
              density="compact"
              class="chart-btn-vertical"
              @click="activeChart = 'pie'"
            >
              <v-icon class="mr-1 chart-icon">mdi-chart-pie</v-icon>
              <span class="btn-text">Status</span>
            </v-btn>
          </div>
        </div>

        <!-- Time Series Analysis Chart -->
        <div v-if="activeChart === 'line'" class="chart-section">
          <div class="chart-wrapper">
            <v-chart
              v-if="chartsReady"
              class="chart-compact"
              :option="lineChartOption"
              :key="`chart-${chartKey}`"
              :loading="chartLoading"
              autoresize
            />
            <div v-else class="chart-compact"></div>
          </div>
        </div>

        <!-- Status Distribution Pie Chart -->
        <div v-if="activeChart === 'pie'" class="chart-section">
          <div class="chart-wrapper">
            <v-chart
              v-if="chartsReady"
              class="chart-compact"
              :option="pieChartOption"
              :key="`pie-${pieChartKey}`"
              :loading="chartLoading"
              autoresize
            />
            <div v-else class="chart-compact"></div>
          </div>
        </div>
      </div>
    </div>

    <confirmDialog.Component
      :is-open="confirmDialog.isOpen"
      @close="confirmDialog.close()"
      @confirm="onSubmitConfirmDialog"
    />

    <tickerRequestDialog.Component
      @push-match-type="pushRequestMatchType"
      :dialog-props="tickerRequestDialog.propData"
      :is-open="tickerRequestDialog.isOpen"
      @close="tickerRequestDialog.close()"
    />

    <crudTimeTickerDialog.Component
      ref="crudTimeTickerDialogRef"
      :dialog-props="crudTimeTickerDialog.propData"
      :is-open="crudTimeTickerDialog.isOpen"
      @close="closeCrudTimeTickerDialog"
      @confirm="closeCrudTimeTickerDialog"
    />

    <exceptionDialog.Component
      :is-open="exceptionDialog.isOpen"
      @close="exceptionDialog.close()"
      :dialog-props="exceptionDialog.propData"
    />

    <bulkDeleteDialog.Component
      :is-open="bulkDeleteDialog.isOpen"
      @close="bulkDeleteDialog.close()"
      @confirm="onConfirmDeleteSelected"
      :dialog-props="bulkDeleteDialog.propData"
    />

    <!-- Chain Jobs Modal -->
    <ChainJobsModal v-model="chainJobsModal.isOpen" @created="onChainJobsCreated" />

    <!-- Details of the job in the page address (?id=) -->
    <TimeTickerDetailPanel
      :open="openJobId !== null"
      :job-id="openJobId"
      :job="openFound?.job ?? null"
      :parent="openFound?.parent ?? null"
      :chain-root="openChainRoot"
      :time-zone="timeZoneStore.effectiveTimeZone"
      :status-color="chipColor"
      :status-label="statusLabel"
      :can-edit="!!openFound && (hasStatus(openFound.job.status, Status.Queued) || hasStatus(openFound.job.status, Status.Idle))"
      :is-running="!!openFound && hasStatus(openFound.job.status, Status.InProgress)"
      :running-again="!!openFound && runningAgain.has(openFound.job.id)"
      :can-force-delete="!!openFound && canBeForceDeleted.includes(openFound.job.id)"
      @close="closeJob"
      @open-job="openJob"
      @edit="panelEdit(false)"
      @duplicate="panelEdit(true)"
      @run-again="openFound && runAgain(openFound.job)"
      @cancel="openFound && requestCancel(openFound.job.id)"
      @delete="openFound && confirmDialog.open({ id: openFound.job.id })"
      @push-match-type="(m: number) => openFound && requestMatchType.set(openFound.job.id, m)"
    />
  </div>
</template>

<style scoped>
.loading-spin {
  animation: spin 1s linear infinite;
}

@keyframes spin {
  from {
    transform: rotate(0deg);
  }
  to {
    transform: rotate(360deg);
  }
}

/* Enhanced Tree Table Styles */
.tree-cell {
  position: relative;
  min-height: 36px;
  padding: 4px 0;
  /* The name sits in the middle of the row, level with the status and the other cells */
  display: flex;
  align-items: center;
}

.tree-structure {
  position: absolute;
  left: 0;
  top: 0;
  bottom: 0;
  pointer-events: none;
}

.tree-svg {
  position: absolute;
  top: 0;
  left: 0;
}

.tree-content {
  position: relative;
  z-index: 1;
  gap: 8px;
}

.tree-expand-btn {
  min-width: 24px !important;
  width: 24px !important;
  height: 24px !important;
  margin-right: 4px;
  transition: all 0.2s ease;
  border-radius: 4px !important;
}

.tree-expand-btn:hover {
  background-color: rgba(100, 181, 246, 0.1) !important;
}

.tree-expand-placeholder {
  width: 28px;
  height: 24px;
  margin-right: 4px;
}

.tree-icon-wrapper {
  display: flex;
  align-items: center;
  justify-content: center;
  position: relative;
  width: 32px;
  height: 24px;
  border-radius: 6px;
  background: rgba(255, 255, 255, 0.05);
  transition: all 0.2s ease;
}

.tree-icon-wrapper:hover {
  background: rgba(255, 255, 255, 0.1);
}

.tree-icon {
  transition: all 0.2s ease;
}

.function-content {
  flex: 1;
  display: flex;
  align-items: center;
  gap: 8px;
}

/* Function Type Chips */
.function-type-chip {
  font-size: 9px !important;
  height: 16px !important;
  font-weight: 600 !important;
  letter-spacing: 0.5px;
}

/* Children Count Chip positioned next to icon */
.tree-icon-wrapper .children-count-chip {
  position: absolute;
  top: -6px;
  right: -8px;
  font-size: 8px !important;
  height: 14px !important;
  min-width: 14px !important;
  padding: 0 4px !important;
  font-weight: 700 !important;
  z-index: 2;
}

/* Animation for expand/collapse */
@keyframes treeExpand {
  from {
    opacity: 0;
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}

.tree-cell {
  animation: treeExpand 0.2s ease-out;
}

/* Tree Navigation Controls */
.tree-controls {
  display: flex;
  align-items: center;
  gap: 8px;
  margin: 0 16px;
}

.tree-nav-group {
  background: rgba(255, 255, 255, 0.05);
  border-radius: 8px;
  border: 1px solid rgba(255, 255, 255, 0.1);
}

.tree-nav-btn {
  font-size: 0.75rem !important;
  font-weight: 500;
  letter-spacing: 0.3px;
  color: #e0e0e0 !important;
  border-color: rgba(255, 255, 255, 0.1) !important;
  transition: all 0.2s ease;
}

/* 
.tree-level-item {
  font-size: 0.875rem;
  transition: all 0.2s ease;
}

.tree-level-item:hover {
  background: rgba(100, 181, 246, 0.1);
  color: #64b5f6;
} */

/* Tree Row Styling
:deep(.tree-root-row) {
  background-color: rgba(255, 255, 255, 0.02) !important;
  border-left: 3px solid transparent !important;
} */

:deep(.tree-leaf-row .v-data-table__td) {
  font-weight: 400;
  color: #d0d0d0 !important;
}

:deep(.tree-child-row) {
  position: relative;
}

/* Tree Marker Column Styles */
.tree-marker {
  display: flex;
  align-items: center;
  justify-content: flex-end;
  width: 100%;
  height: 32px;
  padding-right: 4px;
}

.tree-marker-svg {
  transition: all 0.2s ease;
}

.tree-marker:hover .tree-marker-svg line {
  stroke: rgba(100, 181, 246, 0.6) !important;
}

.tree-marker:hover .tree-marker-svg circle {
  fill: rgba(100, 181, 246, 0.6) !important;
}

/* Hover effects for tree rows */
:deep(.tree-root-row):hover {
  background-color: rgba(100, 180, 246, 0.1) !important;
}

/* Responsive Tree Controls */
@media (max-width: 768px) {
  .tree-controls {
    margin: 8px 0;
    justify-content: center;
  }

  .tree-nav-btn {
    font-size: 0.7rem !important;
    padding: 4px 8px !important;
  }
}

/* Dashboard Layout */
.time-ticker-dashboard {
  background: #212121;
  min-height: 100vh;
  font-family: 'Inter', -apple-system, BlinkMacSystemFont, sans-serif;
  position: relative;
  color: #e0e0e0;
}

/* Content Section */
.dashboard-content {
  max-width: var(--dashboard-max-width);
  margin: 0 auto;
  padding: 32px 24px 16px 24px;
}

/* Table Section */
.table-section {
  background: #2a2a2a;
  border: 1px solid rgba(255, 255, 255, 0.08);
  border-radius: 12px;
  box-shadow: none;
  padding: 20px;
}

.section-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 20px;
  flex-wrap: wrap;
  gap: 16px;
}

.section-title {
  font-size: 1.125rem;
  font-weight: 700;
  color: #e0e0e0;
  margin: 0;
  display: flex;
  align-items: center;
  gap: 8px;
}

.section-icon {
  background: rgba(100, 181, 246, 0.2);
  border-radius: 6px;
  padding: 6px;
}

.table-controls {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 20px;
  flex-wrap: wrap;
  width: 100%;
}

/* Premium Action Buttons */
.primary-actions {
  display: flex;
  align-items: center;
}

.action-group {
  display: flex;
  align-items: center;
  gap: 8px;
}

.premium-action-btn {
  display: flex;
  align-items: center;
  gap: 8px;
  padding: 10px 16px;
  border: none;
  border-radius: 12px;
  cursor: pointer;
  font-weight: 600;
  font-size: 0.875rem;
  letter-spacing: 0.4px;
  transition: all 0.3s cubic-bezier(0.4, 0, 0.2, 1);
  position: relative;
  overflow: hidden;
  min-height: 40px;
}

.premium-action-btn .btn-icon {
  display: flex;
  align-items: center;
  justify-content: center;
  width: 20px;
  height: 20px;
  border-radius: 6px;
  transition: all 0.3s ease;
}

.premium-action-btn .btn-text {
  font-weight: 600;
  letter-spacing: 0.3px;
  white-space: nowrap;
}



.primary-action {
  background: #1976d2;
  color: #ffffff;
}

.primary-action:hover {
  background: #1565c0;
}


.secondary-action {
  background: linear-gradient(135deg, rgba(255, 255, 255, 0.1) 0%, rgba(255, 255, 255, 0.05) 100%);
  color: #e0e0e0;
  border: 1px solid rgba(255, 255, 255, 0.15);
}

.secondary-action:hover {
  background: linear-gradient(135deg, rgba(255, 255, 255, 0.15) 0%, rgba(255, 255, 255, 0.08) 100%);
  border-color: rgba(255, 255, 255, 0.25);
  box-shadow: 0 8px 25px rgba(0, 0, 0, 0.3);
}

.secondary-action .btn-icon {
  background: rgba(100, 181, 246, 0.2);
  color: #64b5f6;
}

.tertiary-action {
  background: transparent;
  color: #e0e0e0;
  border: 1px solid rgba(255, 255, 255, 0.16);
}

.tertiary-action:hover {
  background: rgba(255, 255, 255, 0.06);
}


/* Search and Info Group */
.search-info-group {
  display: flex;
  align-items: center;
  gap: 12px;
  flex: 1 1 520px;
  flex-wrap: wrap;
  justify-content: center;
}

.status-chip {
  border: 1px solid rgba(255, 255, 255, 0.1);
}

/* Utility Actions */
.utility-actions {
  display: flex;
  align-items: center;
  gap: 8px;
}

.utility-btn {
  border: 1px solid rgba(255, 255, 255, 0.05);
  transition: all 0.2s ease;
}

.utility-btn:hover {
  background: rgba(255, 255, 255, 0.08);
  border-color: rgba(255, 255, 255, 0.15);
}

.action-btn {
  font-weight: 600;
  text-transform: none;
  letter-spacing: 0.5px;
  border-radius: 12px;
  box-shadow: 0 4px 12px rgba(0, 0, 0, 0.15);
  transition: all 0.3s ease;
}

/* Modern Action Buttons */
.action-buttons-container {
  display: flex;
  flex-wrap: nowrap;
  min-width: 112px; /* two inline actions and the menu, in one row */
  align-items: center;
  gap: 6px;
  padding: 2px;
}

.action-btn-wrapper {
  position: relative;
  transition: all 0.2s cubic-bezier(0.4, 0, 0.2, 1);
}

.action-btn-wrapper.action-btn-disabled {
  opacity: 0.4;
  pointer-events: none;
}

.modern-action-btn {
  display: flex;
  align-items: center;
  justify-content: center;
  width: 32px;
  height: 32px;
  border: none;
  border-radius: 8px;
  background: rgba(255, 255, 255, 0.05);
  border: 1px solid rgba(255, 255, 255, 0.1);
  cursor: pointer;
  transition: all 0.3s cubic-bezier(0.4, 0, 0.2, 1);
  position: relative;
  overflow: hidden;
}

.modern-action-btn::before {
  content: '';
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  bottom: 0;
  background: linear-gradient(135deg, rgba(255, 255, 255, 0.1), rgba(255, 255, 255, 0.05));
  opacity: 0;
  transition: opacity 0.3s ease;
}

.modern-action-btn:hover::before {
  opacity: 1;
}

.modern-action-btn:hover {
  box-shadow: 0 8px 25px rgba(0, 0, 0, 0.3);
  border-color: rgba(255, 255, 255, 0.2);
}

.modern-action-btn:active {
  transform: translateY(0);
  transition: transform 0.1s ease;
}

.modern-action-btn:disabled {
  cursor: not-allowed;
  opacity: 0.5;
  transform: none !important;
  box-shadow: none !important;
}

/* Button-specific colors */
.cancel-btn {
  color: rgba(66, 66, 66, 0.9);
  border-color: rgba(255, 183, 77, 0.2);
}

.cancel-btn.active {
  background: rgba(255, 183, 77, 0.15);
  color: #ff9800;
  border-color: rgba(255, 152, 0, 0.4);
  box-shadow: 0 0 20px rgba(255, 152, 0, 0.3);
}

.cancel-btn:hover {
  border-color: rgba(255, 183, 77, 0.5);
  box-shadow: 0 8px 25px rgba(255, 183, 77, 0.4);
}

.unbatch-btn {
  color: #f44336;
  border-color: rgba(244, 67, 54, 0.2);
  background: rgba(244, 67, 54, 0.1);
}

.unbatch-btn:hover {
  border-color: rgba(244, 67, 54, 0.5);
  box-shadow: 0 8px 25px rgba(244, 67, 54, 0.4);
  background: rgba(244, 67, 54, 0.15);
}

.unbatch-btn.loading {
  opacity: 0.7;
  pointer-events: none;
}

.unbatch-btn:disabled {
  opacity: 0.5;
  cursor: not-allowed;
}

.edit-btn {
  color: #64b5f6;
  border-color: rgba(100, 181, 246, 0.2);
}

.edit-btn:hover {
  border-color: rgba(100, 181, 246, 0.5);
  box-shadow: none;
  background: rgba(100, 181, 246, 0.15);
}

.run-btn {
  color: #4caf50;
  border-color: rgba(76, 175, 80, 0.2);
}

.run-btn:hover {
  border-color: rgba(76, 175, 80, 0.5);
  background: rgba(76, 175, 80, 0.15);
}

.duplicate-btn {
  color: #81c784;
  border-color: rgba(129, 199, 132, 0.2);
}

.duplicate-btn:hover {
  border-color: rgba(129, 199, 132, 0.5);
  box-shadow: 0 8px 25px rgba(129, 199, 132, 0.4);
  background: rgba(129, 199, 132, 0.15);
}

.delete-btn {
  color: #e57373;
  border-color: rgba(229, 115, 115, 0.2);
}

.delete-btn.active {
  background: rgba(229, 115, 115, 0.15);
  color: #f44336;
  border-color: rgba(244, 67, 54, 0.4);
}

.delete-btn:hover {
  border-color: rgba(229, 115, 115, 0.5);
  background: rgba(229, 115, 115, 0.15);
}

.expansion-button {
  transition: all 0.2s ease;
  border-radius: 6px;
}

.search-field {
  background: rgba(255, 255, 255, 0.05);
  border-radius: 8px;
}

.search-field :deep(.v-field__outline) {
  border-color: rgba(255, 255, 255, 0.2);
}

.search-field :deep(.v-field--focused .v-field__outline) {
  border-color: #64b5f6;
}

.refresh-btn {
  color: #64b5f6;
}

.batch-btn,
.unbatch-btn,
.create-batch-btn {
  font-weight: 600;
  text-transform: none;
  letter-spacing: 0.5px;
  border-radius: 8px;
  box-shadow: 0 2px 8px rgba(0, 0, 0, 0.15);
  transition: all 0.3s ease;
}

.create-batch-btn {
  border: 2px solid rgba(100, 181, 246, 0.5);
}

.create-batch-btn:hover {
  border-color: rgba(100, 181, 246, 0.8);
  background: rgba(100, 181, 246, 0.1);
}

.clear-btn {
  color: #9e9e9e;
  transition: all 0.2s ease;
}

.table-container {
  background: linear-gradient(135deg, rgba(0, 0, 0, 0.25) 0%, rgba(0, 0, 0, 0.15) 100%);
  border-radius: 12px;
  overflow: hidden;
  border: 1px solid rgba(255, 255, 255, 0.15) !important;
  box-shadow: none;
}

/* Enhanced table styles */
.enhanced-table {
  border-radius: 8px;
  overflow: hidden;
  background: transparent;
}

/* Dense table styling */
.dense-table {
  font-size: 0.875rem;
}

:deep(.enhanced-table .v-data-table__td) {
  /* The same cell size as the Cron Tickers list, so both lists read alike */
  padding: 8px 12px !important;
  font-size: 0.875rem;
  line-height: 1.3;
  height: 52px;
}
:deep(.enhanced-table thead th) {
  padding: 10px 12px !important;
}
/* Short values (times, durations) stay on one line instead of breaking inside a word */
:deep(.enhanced-table tbody td.cell-nowrap) {
  white-space: nowrap;
  overflow-wrap: normal;
}

/* Let cell contents wrap, so the table fits its container instead of scrolling sideways.
   Header cells share the same class and keep whole words, so only the table body may break inside a word. */
:deep(.enhanced-table tbody .v-data-table__td) {
  overflow-wrap: anywhere;
}

:deep(.enhanced-table .v-data-table__wrapper) {
  border-radius: 12px;
  background: transparent;
  border-left: none !important;
  border-right: none !important;
  border: none !important;
}

/* Allow main table borders to show naturally */

:deep(.enhanced-table .v-data-table-header) {
  background: linear-gradient(135deg, rgba(100, 181, 246, 0.15) 0%, rgba(100, 181, 246, 0.05) 100%);
  border-bottom: 2px solid rgba(100, 181, 246, 0.3);
  font-weight: 600;
  font-size: 0.75rem;
  color: #ffffff;
  text-transform: none;
  letter-spacing: 0.8px;
  box-shadow: none;
}

:deep(.enhanced-table .v-data-table__tr) {
  transition: all 0.3s cubic-bezier(0.4, 0, 0.2, 1);
  border-bottom: 1px solid rgba(255, 255, 255, 0.05);
  position: relative;
  min-height: 32px;
  height: 32px;
}

:deep(.dense-table .v-data-table__tr) {
  min-height: 32px !important;
  height: 32px !important;
}

:deep(.enhanced-table .v-data-table__tr::after) {
  content: '';
  position: absolute;
  bottom: 0;
  left: 40px; /* Start after the selection column */
  right: 0;
  height: 1px;
  background: linear-gradient(90deg, transparent, rgba(255, 255, 255, 0.08), transparent);
}

/* Removed - replaced with uniform #353535 background */

/* Status chip styles - Dense */
.status-chip {
  transition: all 0.2s ease;
  cursor: pointer;
  font-weight: 600;
  letter-spacing: 0.3px;
  font-size: 0.75rem !important;
  height: 20px !important;
  min-height: 20px !important;
  padding: 0 6px !important;
}
/* The status in the list: the size of the chips on the Cron Tickers list */
:deep(.enhanced-table .v-chip.status-chip) {
  height: 24px !important;
  font-size: 0.75rem !important;
  padding: 0 10px !important;
}

:deep(.status-chip .v-chip__content) {
  font-size: 0.75rem !important;
  line-height: 1.2;
  padding: 0 !important;
}

/* Dense expansion button */
.expansion-button {
  min-width: 24px !important;
  width: 24px !important;
  height: 24px !important;
}

/* Dense function name styling */
.function-name {
  font-size: 0.875rem;
  line-height: 1.2;
}

/* Dense child count badge */
:deep(.v-chip.v-chip--size-x-small) {
  height: 16px !important;
  min-height: 16px !important;
  font-size: 0.65rem !important;
  padding: 0 4px !important;
}

/* Selection styles */
.selection-checkbox {
  margin: 0;
}

/* Remove ::after for selection column specifically */
:deep(.enhanced-table .v-data-table__td:first-child::after) {
  display: none !important;
}

:deep(.enhanced-table .v-data-table__tr .v-data-table__td:first-child::after) {
  content: none !important;
  display: none !important;
}

:deep(.selection-checkbox .v-selection-control) {
  margin: 0;
}

:deep(.selection-checkbox .v-selection-control__input) {
  margin: 0;
}

.selected-row {
  background: linear-gradient(
    135deg,
    rgba(100, 181, 246, 0.1) 0%,
    rgba(100, 181, 246, 0.05) 100%
  ) !important;
  border-left: 3px solid #64b5f6;
}

/* Row hierarchy styles */
/* Let parent rows use original DataTable styling */

.child-row {
  /* Border colors and backgrounds are now handled by inline styles */
  position: relative;
  margin-right: 8px !important;
  padding-right: 20px !important;
}

.orphan-row {
  border-left: 4px solid #ff5722;
  background: linear-gradient(135deg, rgba(255, 87, 34, 0.05) 0%, rgba(255, 87, 34, 0.02) 100%);
}

/* Child Jobs Dropdown */
.child-dropdown-btn {
  font-size: 0.7rem;
  min-width: auto;
  padding: 2px 6px;
  height: 24px;
  border-radius: 12px;
  text-transform: none;
  letter-spacing: 0.3px;
}

.child-jobs-dropdown {
  background: rgba(42, 42, 42, 0.98);
  border-radius: 8px;
  box-shadow: 0 8px 32px rgba(0, 0, 0, 0.4);
  border: 1px solid rgba(255, 255, 255, 0.1);
  min-width: 700px;
  max-width: 800px;
}

.child-dropdown-header {
  padding: 12px 16px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.1);
  background: linear-gradient(135deg, rgba(100, 181, 246, 0.15) 0%, rgba(100, 181, 246, 0.05) 100%);
}

.child-dropdown-title {
  font-weight: 600;
  font-size: 0.9rem;
  color: #ffffff;
  letter-spacing: 0.3px;
}

.child-jobs-table {
  padding: 0;
}

.child-table-row {
  display: flex;
  padding: 8px 12px;
  border-bottom: 1px solid rgba(255, 255, 255, 0.05);
  transition: background-color 0.2s ease;
  align-items: center;
}

.child-table-row:hover {
  background-color: rgba(100, 181, 246, 0.08);
}

.child-table-row:last-child {
  border-bottom: none;
}

.child-col {
  display: flex;
  align-items: center;
  font-size: 0.8rem;
}

.child-col-function {
  flex: 2;
  min-width: 200px;
}

.child-col-status {
  flex: 1;
  min-width: 100px;
  justify-content: center;
}

.child-col-execution {
  flex: 1.5;
  min-width: 140px;
}

.child-col-executed {
  flex: 1.5;
  min-width: 140px;
}

.child-col-actions {
  flex: 0.5;
  min-width: 60px;
  justify-content: center;
}

.child-function-name {
  font-weight: 600;
  color: #e0e0e0;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.child-execution-time,
.child-executed-at {
  font-size: 0.75rem;
  color: #bdbdbd;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.child-action-btn {
  opacity: 0.7;
  transition: opacity 0.2s ease;
}

.child-table-row:hover .child-action-btn {
  opacity: 1;
}

/* Utility classes */
.blue-underline {
  cursor: pointer;
  text-decoration: underline;
  transition: all 0.2s ease;
}

:deep(.blue-badge .v-badge__badge) {
  color: rgb(0, 145, 255) !important;
}

:deep(.red-badge .v-badge__badge) {
  color: #E57373 !important;
}

:deep(.grey-badge .v-badge__badge) {
  color: grey !important;
}

.function-name {
  font-weight: 600;
  color: #e0e0e0;
}

/* Clean Retry Intervals Display */
.retry-display {
  font-family: 'JetBrains Mono', 'Monaco', 'Consolas', monospace;
  font-size: 0.75rem;
  line-height: 1.2;
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.retry-header {
  display: flex;
  align-items: center;
  gap: 8px;
  margin-bottom: 2px;
}

.retry-count-label {
  font-weight: 600;
  color: #64b5f6;
  font-size: 0.8rem;
  padding: 2px 6px;
  background: rgba(100, 181, 246, 0.15);
  border-radius: 4px;
}

.no-retries {
  content: '—';
  color: #6b7280;
  font-style: italic;
  display: inline-block;
}

.no-intervals {
  color: #888;
  font-size: 0.7rem;
  font-style: italic;
}

.retry-sequence {
  display: flex;
  gap: 8px;
  align-items: center;
  flex-wrap: nowrap;
}

.retry-item {
  font-weight: 500;
  transition: color 0.2s ease;
  white-space: nowrap;
}

.retry-item.completed {
  color: #4caf50;
}

.retry-item.active {
  color: #ff9800;
  font-weight: 600;
  animation: retryPulse 1.5s ease-in-out infinite;
  position: relative;
  background: rgba(255, 152, 0, 0.1);
  padding: 2px 4px;
  border-radius: 4px;
  border: 1px solid rgba(255, 152, 0, 0.3);
}

@keyframes retryPulse {
  0%,
  100% {
    opacity: 1;
    transform: scale(1);
    box-shadow: 0 0 0 0 rgba(255, 152, 0, 0.4);
  }
  50% {
    opacity: 0.8;
    box-shadow: 0 0 0 4px rgba(255, 152, 0, 0.1);
  }
}

.retry-item.pending {
  color: #888;
}

.retry-more {
  color: #666;
  font-size: 0.7rem;
  font-style: italic;
  opacity: 0.8;
}

/* Responsive Design */
@media (max-width: 1400px) {
  .header-content,
  .dashboard-content {
    padding-left: 32px;
    padding-right: 32px;
  }
}

@media (max-width: 1024px) {
  .header-content,
  .dashboard-content {
    padding-left: 24px;
    padding-right: 24px;
  }
}

@media (max-width: 768px) {
  .header-content {
    flex-direction: column;
    align-items: stretch;
    text-align: center;
    padding-left: 16px;
    padding-right: 16px;
  }

  .dashboard-content {
    padding: 20px 16px 16px 16px;
  }

  .title-icon {
    padding: 8px;
    border-radius: 8px;
  }

  .metrics-grid {
    grid-template-columns: 1fr;
  }

  .section-header {
    flex-direction: column;
    align-items: stretch;
  }

  .table-controls {
    justify-content: center;
  }
}

@media (max-width: 480px) {
  .dashboard-content {
    padding: 16px 12px 12px 12px;
  }

  .metrics-grid {
    gap: 12px;
  }

  .metric-card {
    padding: 12px;
  }

  .content-card {
    padding: 16px;
  }

  .table-section {
    padding: 16px;
  }
}

::v-deep(.v-data-table) {
  empty-cells: show;
}
::v-deep(td.v-data-table__td:empty) {
  position: relative;
}
::v-deep(td.v-data-table__td:empty)::after {
  content: '—';
  color: #6b7280;
  font-style: italic;
  display: inline-block;
}

/* Analytics Overview Card */
.analytics-overview {
  background: #2a2a2a;
  border: 1px solid rgba(255, 255, 255, 0.08);
  border-radius: 12px;
  box-shadow: none;
  padding: 20px;
  margin: 0 0 24px;
  position: relative;
}


/* Chart Styles */
.chart-toggle-vertical {
  display: flex;
  justify-content: flex-end;
  margin: 0 0 12px;
}

.chart-switch-vertical {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  padding: 4px;
  background: rgba(255, 255, 255, 0.04);
  border: 1px solid rgba(255, 255, 255, 0.1);
  border-radius: 10px;
}

.chart-switch-vertical .toggle-label {
  font-size: 0.7rem;
  font-weight: 600;
  color: #bdbdbd;
  text-transform: none;
  letter-spacing: 1px;
  padding: 4px 0;
  text-align: center;
  display: none;
}

.chart-btn-vertical {
  min-width: 64px;
  min-height: 36px;
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: center;
  padding: 6px 12px;
  font-size: 0.75rem;
  text-transform: none;
  background: rgba(255, 255, 255, 0.05);
  border: 1px solid transparent;
  transition: all 0.3s ease;
  position: relative;
}

.chart-btn-vertical.v-btn--active {
  background: #1976d2;
  color: #ffffff;
}

.chart-btn-vertical:not(.v-btn--active):hover {
  background: rgba(255, 255, 255, 0.08);
}

.chart-btn-vertical .chart-icon {
  font-size: 20px;
  margin-right: 4px;
}

.chart-btn-vertical .btn-text {
  font-size: 0.7rem;
  font-weight: 500;
  white-space: nowrap;
}

.chart-section {
  margin: 0;
  display: flex;
  flex-direction: column;
  align-items: stretch;
  text-align: center;
  width: 100%;
  animation: fadeIn 0.3s ease-in-out;
}

.chart-wrapper {
  height: 420px;
  width: 100%;
  max-width: 100%;
  margin: 0;
  position: relative;
  overflow: hidden;
}

.chart-compact {
  width: 100%;
  height: 100%;
}

@keyframes fadeIn {
  from {
    opacity: 0;
    transform: translateY(10px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}

/* Responsive Chart Styles */
@media (max-width: 1400px) {

  .chart-btn-vertical {
    min-width: 56px;
    min-height: 32px;
    font-size: 0.7rem;
  }

  .chart-wrapper {
    height: 380px;
  }
}

@media (max-width: 768px) {

  .chart-btn-vertical {
    min-width: 44px;
    min-height: 30px;
    font-size: 0.65rem;
    padding: 4px 8px;
  }

  .btn-text {
    font-size: 0.6rem;
  }

  .chart-wrapper {
    height: 320px;
  }
}

/* Opens the detail panel; looks like the name it replaces */
.function-open {
  background: none;
  border: 0;
  padding: 0;
  font: inherit;
  text-align: left;
  cursor: pointer;
}
.function-open:hover {
  color: #64b5f6;
  text-decoration: underline;
  text-underline-offset: 2px;
}
.function-open:focus-visible {
  outline: 2px solid #64b5f6;
  outline-offset: 2px;
  border-radius: 2px;
}
:deep(tr.row-open > td) {
  background: rgba(100, 181, 246, 0.08) !important;
}
:deep(tr.row-open > td:first-child) {
  box-shadow: inset 3px 0 0 #64b5f6;
}
:deep(tbody tr) {
  cursor: pointer;
}
.table-section {
  margin-bottom: 24px;
}
</style>
