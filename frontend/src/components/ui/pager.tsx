import { useRef } from 'react'
import { Button, Flex, Text } from '@chakra-ui/react'
import { useTranslation } from 'react-i18next'
import { lastPageOf } from './paging.ts'

/**
 * The footer of a paged list's window: the range on the trailing edge in a 110px minimum slot,
 * and Previous and Next once there is more than one page. The focus stays on the pager: on the
 * first or last page the button just pressed is disabled, which would drop the focus to the
 * body, so it passes to the other one. `page` counts from 0.
 */
export function Pager(props: {
  page: number
  total: number
  size: number
  onPage: (page: number) => void
}) {
  const { t } = useTranslation('common')
  const previousButton = useRef<HTMLButtonElement>(null)
  const nextButton = useRef<HTMLButtonElement>(null)
  const { page, total, size } = props
  const from = total === 0 ? 0 : page * size + 1
  const to = Math.min(total, (page + 1) * size)
  const lastPage = lastPageOf(total, size)

  const turn = (target: number) => {
    if (target === 0) nextButton.current?.focus()
    if (target === lastPage) previousButton.current?.focus()
    props.onPage(target)
  }

  return (
    <Flex
      align="center"
      justify="flex-end"
      gap="12px"
      px={{ base: '16px', sm: '20px' }}
      py="12px"
      bg="bg.subtle"
      borderTopWidth="ink"
      borderColor="border.control"
    >
      <Text
        minW="110px"
        textAlign="right"
        fontFamily="mono"
        fontSize="12px"
        fontWeight="600"
        letterSpacing="0.04em"
      >
        {t('pager.range', { from, to, total })}
      </Text>
      {/* With every item on one page there is nowhere to turn. */}
      {lastPage > 0 && (
        <>
          <Button
            ref={previousButton}
            variant="outline"
            size="sm"
            disabled={page === 0}
            onClick={() => turn(page - 1)}
          >
            {t('pager.previous')}
          </Button>
          <Button
            ref={nextButton}
            variant="outline"
            size="sm"
            disabled={to >= total}
            onClick={() => turn(page + 1)}
          >
            {t('pager.next')}
          </Button>
        </>
      )}
    </Flex>
  )
}
