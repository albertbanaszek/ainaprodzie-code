import { Box, Button, Menu, Portal } from '@chakra-ui/react'
import { CONTROL_STYLE, TOUCH_FLOOR } from './control-style.ts'

export interface ChoiceOption<V extends string> {
  value: V
  label: string
}

/**
 * One choice out of a short ladder of values, behind a button that shows the current one. It
 * stands where a `SegmentedToggle` would not fit its values side by side (four words, in two
 * languages, in a table cell), and where the choice must never change on the way past another:
 * the arrow keys only move the highlight of the open list, and Enter, Space or a click on an item
 * makes the change, so a stop is never one stray key away. `label` names the control for a screen
 * reader, which hears "label, current value". Choosing the value the control already has changes
 * nothing. `busy` marks a save under way and keeps the button's face and width: the button stays
 * enabled, so the focus stays on it, and the caller ignores a choice made meanwhile.
 */
export function ChoiceMenu<V extends string>(props: {
  label: string
  options: ChoiceOption<V>[]
  value: V
  onChange: (value: V) => void
  busy?: boolean
}) {
  const current = props.options.find((option) => option.value === props.value)
  return (
    <Menu.Root positioning={{ placement: 'bottom-start', sameWidth: true }} lazyMount unmountOnExit>
      <Menu.Trigger asChild>
        <Button
          type="button"
          variant="outline"
          size="md"
          w="full"
          maxW="240px"
          minH="40px"
          css={[CONTROL_STYLE.css, TOUCH_FLOOR]}
          justifyContent="space-between"
          gap="8px"
          aria-busy={props.busy}
          aria-label={`${props.label}, ${current?.label ?? props.value}`}
        >
          <Box as="span" minW="0" truncate>
            {current?.label ?? props.value}
          </Box>
          <Caret />
        </Button>
      </Menu.Trigger>
      <Portal>
        <Menu.Positioner>
          <Menu.Content
            bg="bg.panel"
            borderWidth="ink"
            borderColor="border.control"
            borderRadius="control"
            boxShadow="raised"
            p="0"
            overflow="hidden"
            aria-label={props.label}
          >
            <Menu.RadioItemGroup value={props.value}>
              {props.options.map((option) => (
                <Menu.RadioItem
                  key={option.value}
                  value={option.value}
                  // The item's own click, which Enter and Space on the highlighted item also make,
                  // so the choice never depends on which item the menu thinks it has highlighted.
                  onClick={() => {
                    if (option.value !== props.value) props.onChange(option.value)
                  }}
                  gap="8px"
                  px="12px"
                  minH="40px"
                  css={[CONTROL_STYLE.css, TOUCH_FLOOR]}
                  cursor="pointer"
                  fontSize="14px"
                  color="fg"
                  _highlighted={{ bg: 'bg.subtle' }}
                >
                  {/* The slot is always there, so the checked item's label never moves. */}
                  <Box as="span" display="inline-flex" w="14px" flexShrink="0">
                    <Menu.ItemIndicator>
                      <Check />
                    </Menu.ItemIndicator>
                  </Box>
                  <Menu.ItemText>{option.label}</Menu.ItemText>
                </Menu.RadioItem>
              ))}
            </Menu.RadioItemGroup>
          </Menu.Content>
        </Menu.Positioner>
      </Portal>
    </Menu.Root>
  )
}

function Caret() {
  return (
    <Box as="span" display="inline-flex" flexShrink="0" color="fg.muted" aria-hidden="true">
      <svg
        viewBox="0 0 12 12"
        width="12"
        height="12"
        fill="none"
        stroke="currentColor"
        strokeWidth="1.5"
        strokeLinecap="round"
        strokeLinejoin="round"
      >
        <path d="M3 4.5l3 3 3-3" />
      </svg>
    </Box>
  )
}

function Check() {
  return (
    <svg
      viewBox="0 0 14 14"
      width="14"
      height="14"
      fill="none"
      stroke="currentColor"
      strokeWidth="2"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      <path d="M2.5 7.5l3 3 6-7" />
    </svg>
  )
}
