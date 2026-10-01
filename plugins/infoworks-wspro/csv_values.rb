# Versioned complex cells inside the existing sectioned CSV (no literal commas/newlines).
#
# Helper (no entry point). Converts WS Pro field values into single CSV cells and back.
# Used by export_to_desktop.rb (encode) and target_inspection.rb (capture); decode is the
# reverse used when reading cells back. Plain scalars are written as-is; structures, arrays
# and strings containing commas/newlines become 'CCTECH_JSON_V1:' + Base64(JSON) so the simple
# comma-split CSV format never breaks. Reads/writes no files.
require 'json'
require 'base64'
module CCTechCsvValues
  # PREFIX marks an encoded cell (versioned so the format can evolve); LIMIT caps row/element
  # counts to guard against corrupt or runaway data.
  PREFIX='CCTECH_JSON_V1:'.freeze
  LIMIT=100000
  # Converts one raw WS Pro value into plain Ruby data (Hash/Array/String/Numeric/bool/nil).
  # Recurses into WSStructure fields (tables nested inside a cell), max depth 4.
  # Raises instead of guessing, so an export never silently loses or blanks data.
  def self.capture(field,value,depth=0)
    raise 'Nested source structure is too deep' if depth>4
    return nil if value.nil?
    type=field.data_type
    if type.start_with?('WSStructure')
      count=value.length
      raise 'Structure exceeds row limit' unless count.is_a?(Integer) && count.between?(0,LIMIT)
      # An empty collection has no child values to read; metadata may be absent.
      return {'kind'=>'structure','rows'=>[]} if count==0
      children=field.fields
      raise "Structure field schema unavailable for #{count} populated record(s); no export was sent" unless children && !children.empty?
      rows=[]
      value.each do |row|
        record={}
        children.each { |child| record[child.name]=capture(child,row[child.name],depth+1) }
        rows << record
      end
      {'kind'=>'structure','rows'=>rows}
    elsif type.start_with?('Array:')
      raise 'Numeric array unavailable/oversized' unless value.is_a?(Array) && value.length<=LIMIT
      {'kind'=>'array','values'=>value}
    elsif value.is_a?(String) || value.is_a?(Numeric) || value==true || value==false
      value
    else
      raise "Unsupported export value type: #{type}; cannot serialize by object description"
    end
  end
  # Produces the text written into a CSV cell: '' for nil, plain text for simple values,
  # or the prefixed Base64 JSON payload for complex/unsafe values.
  def self.encode(field,value)
    value=capture(field,value)
    return '' if value.nil?
    if value.is_a?(Hash) || (value.is_a?(String) && (value.include?(',') || value.include?("\n") || value.include?("\r") || value.start_with?(PREFIX)))
      payload=value.is_a?(Hash) ? value : {'kind'=>'value','value'=>value}
      PREFIX+Base64.strict_encode64(JSON.generate(payload))
    else
      value.to_s
    end
  end
  # Reverses encode for one cell. Non-prefixed strings pass through unchanged; encoded cells
  # are size-checked (1 MiB) before decoding. Wrapped scalars ('kind'=>'value') are unwrapped.
  def self.decode(value)
    return value unless value.is_a?(String) && value.start_with?(PREFIX)
    raise 'Encoded cell exceeds limit' if value.bytesize>1024*1024
    parsed=JSON.parse(Base64.strict_decode64(value[PREFIX.length..-1]))
    raise 'Invalid encoded cell' unless parsed.is_a?(Hash)
    parsed['kind']=='value' ? parsed.fetch('value') : parsed
  end
end
